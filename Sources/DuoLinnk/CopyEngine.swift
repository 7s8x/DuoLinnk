import Foundation
import Darwin

enum CopyMode: String, CaseIterable { case smart = "智能复制", physical = "物理复制", clone = "仅 APFS 克隆" }
enum CopyMethod: String { case clone = "APFS 克隆", native = "系统复制", stream = "直接读写" }

struct CopyStamp: Equatable {
    let key: Key
    let bytes, seconds, nanos: Int64
    init(_ s: stat) {
        key = Fact(s).key
        bytes = s.st_size
        seconds = Int64(s.st_mtimespec.tv_sec)
        nanos = Int64(s.st_mtimespec.tv_nsec)
    }
}

struct CopyItem {
    let entry: Entry
    var stamp: CopyStamp?
    var method: CopyMethod?
    var status: String
    var skipped: Bool { method == nil && status != "目录" && status != "合并" }
}

struct CopyPlan: Identifiable {
    let id = UUID()
    let sources: [Source]
    let dest: URL
    let root: Key
    let volumeID: String?
    let mode: CopyMode
    let attributes: Bool
    let skipHidden: Bool
    let free: Int64?
    var items = [CopyItem]()
    var count = 0, folders = 0, skipped = 0, clones = 0
    var size: Int64 = 0, writes: Int64 = 0
    var canClone = true
    var blocked: String?
    func fits(_ available:Int64?) -> Bool { available.map {writes <= $0} ?? true }
    var ready: Bool { blocked == nil && (count > 0 || folders > 0) }
    var title: String { sources.first!.url.lastPathComponent + (sources.count > 1 ? " +\(sources.count-1)" : "") + " → " + dest.lastPathComponent }
    var reason: String {
        if let blocked { return blocked }
        if count == 0 { return folders > 0 ? "仅创建空目录结构" : "没有可复制的项目" }
        if clones == count { return "同一 APFS 卷，副本可独立修改。同盘副本不能防止磁盘损坏。" }
        if clones > 0 { return "同卷文件采用克隆，其余文件独立写入。" }
        return mode == .physical ? "逐字节复制，不使用克隆或硬链接。" : "普通文件使用系统复制，大文件分块读写。"
    }
}

// Cooperative, in-process pause. The gate never survives a restart.
final class CopyGate: @unchecked Sendable {
    private let condition = NSCondition()
    private var paused = false
    var isPaused:Bool {
        condition.lock()
        defer {condition.unlock()}
        return paused
    }
    func setPaused(_ value:Bool) {
        condition.lock()
        paused = value
        condition.broadcast()
        condition.unlock()
    }
    func checkpoint() throws {
        condition.lock()
        defer {condition.unlock()}
        while paused && !Task.isCancelled { _ = condition.wait(until:Date(timeIntervalSinceNow:0.25)) }
        try Task.checkCancellation()
    }
}

struct CopyProgress {
    var file = "", method = ""
    var finished = 0, directories = 0, failed = 0
    var logical: Int64 = 0, transferred: Int64 = 0
    var needsFallback = false
    var notes = [String]()
    mutating func note(_ text:String) {
        if notes.count < 100 { notes.append(text) }
    }
}

extension Engine {
    static func copyMethod(mode:CopyMode, cloneAvailable:Bool, size:Int64) -> CopyMethod? {
        if mode == .physical { return .stream }
        if cloneAvailable { return .clone }
        if mode == .clone { return nil }
        return size >= 16*1024*1024 ? .stream : .native
    }

    private func capacity(_ dest:URL) -> Int64? {
        (try? FileManager.default.attributesOfFileSystem(forPath:dest.path)[.systemFreeSize] as? NSNumber)?.int64Value
    }

    func planCopy(_ sources:[Source], to dest:URL, mode:CopyMode, attributes:Bool = true, skipHidden:Bool = false) throws -> CopyPlan {
        let tree = try inventory(sources,dest,skipHidden:skipHidden,stopOnConflict:false,links:false)
        var plan = CopyPlan(sources:sources,dest:dest,root:tree.destKey,volumeID:tree.volumeID,
                            mode:mode,attributes:attributes,skipHidden:skipHidden,free:capacity(dest))
        let apfs = (try? dest.resourceValues(forKeys:[.volumeSupportsFileCloningKey]).volumeSupportsFileCloning) == true
            && (try? StorageCheck.inspect(dest).format.uppercased().contains("APFS")) == true
        for entry in tree.entries {
            try Task.checkCancellation()
            var item = CopyItem(entry:entry,status:entry.result)
            if entry.result == "目录" { plan.folders += 1 }
            if entry.result == "已关联" { item.status = "同一文件，已跳过" }
            if entry.result == "待创建" {
                var s = stat()
                guard lstat(entry.src.path,&s) == 0, Fact(s).key == entry.key, Fact(s).file, !Fact(s).cloud
                else { throw Failure("来源已变化") }
                let same = s.st_dev == tree.destKey.dev
                let clone = same && apfs && !StorageCheck.isSyncPath(dest) && !StorageCheck.isSyncPath(entry.src)
                item.stamp = CopyStamp(s)
                if !clone {plan.canClone = false}
                let method = Self.copyMethod(mode:mode,cloneAvailable:clone,size:s.st_size)
                if method == nil {
                    item.status = "不可克隆"
                    plan.blocked = "仅克隆要求所有待复制文件位于同一支持克隆的 APFS 卷。"
                } else {
                    item.method = method
                    item.status = "待复制"
                    plan.size += s.st_size
                    if method == .clone { plan.clones += 1 } else { plan.writes += s.st_size }
                    plan.count += 1
                }
            }
            if item.skipped { plan.skipped += 1 }
            plan.items.append(item)
        }
        if !plan.fits(plan.free) { plan.blocked = "目标空间不足" }
        return plan
    }

    private func checkParent(_ fd:Int32, _ parent:Key, _ url:URL) throws {
        var s = stat()
        guard fstat(fd,&s) == 0, Fact(s).key == parent, !Fact(s).cloud, fact(url)?.key == parent
        else { throw Failure("目标目录已变化") }
    }

    private func writeCopy(_ item:CopyItem, parent:Key, plan:CopyPlan, gate:CopyGate, progress:(Int64)->Void) throws -> Key? {
        let e = item.entry, path = e.dst.deletingLastPathComponent(), name = e.dst.lastPathComponent
        let to = try directory(path,dev:parent.dev)
        defer { close(to) }
        try checkParent(to,parent,path)
        var s = stat()
        if e.dir {
            if let key = e.key {
                guard let src = fact(e.src), src.key == key, src.dir, !src.cloud else {throw Failure("来源已变化")}
            }
            if item.status == "目录", mkdirat(to,name,0o755) != 0 { throw systemError(name) }
            guard fstatat(to,name,&s,AT_SYMLINK_NOFOLLOW) == 0, Fact(s).dir, !Fact(s).cloud,
                  s.st_dev == parent.dev, item.status == "目录" || Fact(s).key == e.targetDirectoryKey
            else { throw Failure("目标目录已变化") }
            return Fact(s).key
        }
        guard let stamp = item.stamp, let method = item.method else {throw Failure("来源已变化")}
        let input = open(e.src.path,O_RDONLY|O_NOFOLLOW_ANY|O_NONBLOCK)
        guard input >= 0 else {throw systemError(e.src.path)}
        defer { close(input) }
        func unchanged() -> Bool {
            var current = stat()
            return fstat(input,&current) == 0 && Fact(current).file && !Fact(current).cloud
                && CopyStamp(current) == stamp && fact(e.src)?.key == stamp.key
        }
        guard unchanged() else {throw Failure("来源已变化")}
        guard fstatat(to,name,&s,AT_SYMLINK_NOFOLLOW) != 0, errno == ENOENT else {throw Failure("目标已变化")}
        let temp = ".duolinnk-" + UUID().uuidString + ".partial"
        let output: Int32
        if method == .clone {
            guard fclonefileat(input,to,temp,0) == 0 else {
                if plan.mode == .smart && [ENOTSUP,EXDEV,EINVAL,ENOSYS].contains(errno) {
                    throw Failure("克隆不可用，请改用物理复制并重新预检。")
                }
                throw systemError(name)
            }
            output = openat(to,temp,O_RDONLY|O_NOFOLLOW|O_NONBLOCK)
        } else {
            output = openat(to,temp,O_CREAT|O_EXCL|O_WRONLY|O_NOFOLLOW,0o600)
        }
        guard output >= 0 else { throw systemError(temp) }
        defer { close(output) }
        guard fstat(output,&s) == 0, Fact(s).file, Fact(s).key != stamp.key else {throw Failure("目标已变化")}
        let owned = Fact(s).key
        var committed = false
        defer {
            var tmp = stat()
            if !committed && fstatat(to,temp,&tmp,AT_SYMLINK_NOFOLLOW) == 0 && Fact(tmp).key == owned {
                unlinkat(to,temp,0)
            }
        }
        switch method {
        case .clone: break
        case .native:
            guard fcopyfile(input,output,nil,copyfile_flags_t(COPYFILE_DATA)) == 0 else {throw systemError(name)}
        case .stream:
            try streamCopy(input,output,stamp.bytes,gate,progress)
        }
        if method != .clone {
            // Preserve extended attributes (including quarantine) independently of the data path.
            guard fcopyfile(input,output,nil,copyfile_flags_t(COPYFILE_XATTR)) == 0 else {throw systemError(name)}
            if plan.attributes {
                guard fstat(input,&s) == 0, fchmod(output,s.st_mode & 0o777) == 0,
                      futimens(output,[s.st_atimespec,s.st_mtimespec]) == 0 else { throw systemError(name) }
            }
            guard fsync(output) == 0 else { throw systemError(name) }
        }
        try gate.checkpoint()
        guard unchanged() else {throw Failure("来源已变化")}
        try checkParent(to,parent,path)
        guard fstatat(to,temp,&s,AT_SYMLINK_NOFOLLOW) == 0, Fact(s).key == owned, s.st_size == stamp.bytes,
              Fact(s).file else {throw Failure("目标已变化")}
        // Exclusive publication is essential even if the destination was absent at preflight.
        guard renameatx_np(to,temp,to,name,UInt32(RENAME_EXCL)) == 0 else {throw systemError(name)}
        committed = true
        return nil
    }

    private func streamCopy(_ input:Int32,_ output:Int32,_ size:Int64,_ gate:CopyGate,_ progress:(Int64)->Void) throws {
        let buffer = UnsafeMutableRawPointer.allocate(byteCount:1024*1024,alignment:16)
        defer {buffer.deallocate()}
        var done:Int64 = 0
        while done < size {
            try gate.checkpoint()
            let n = read(input,buffer,Int(min(1024*1024,size-done)))
            if n < 0 && errno == EINTR {continue}
            if n < 0 {throw systemError("读取失败")}
            guard n > 0 else {throw Failure("来源已变化")}
            var offset = 0
            while offset < n {
                let written = write(output,buffer.advanced(by:offset),n-offset)
                if written < 0 && errno == EINTR {continue}
                guard written > 0 else {throw systemError("写入失败")}
                offset += written
            }
            done += Int64(n)
            progress(done)
        }
    }

    func copy(_ plan:CopyPlan, gate:CopyGate = CopyGate(), update:(CopyProgress)->Void = {_ in}) throws -> CopyProgress {
        guard plan.ready else {throw Failure(plan.reason)}
        guard let root = fact(plan.dest), root.key == plan.root, root.dir, !root.cloud,
              volume(plan.dest) == plan.volumeID else {throw Failure("目标卷已变化")}
        if !plan.fits(capacity(plan.dest)) {throw Failure("目标空间不足")}
        var parents = [plan.dest.path:plan.root], state = CopyProgress()
        var next = 0.0
        for item in plan.items {
            do {try gate.checkpoint()} catch {break}
            let e = item.entry
            if item.skipped {continue}
            state.file = e.src.lastPathComponent
            state.method = item.method?.rawValue ?? item.status
            func report(_ delta:Int64) {
                let now = ProcessInfo.processInfo.systemUptime
                guard now >= next || (delta >= 1024*1024 && delta == item.stamp?.bytes) else {return}
                next = now + 0.15
                var snapshot = state
                snapshot.logical += delta
                snapshot.transferred += delta
                update(snapshot)
            }
            report(0)
            if Task.isCancelled {break}
            do {
                guard let parent = parents[e.dst.deletingLastPathComponent().path] else {throw Failure("目标目录已变化")}
                if let key = try writeCopy(item,parent:parent,plan:plan,gate:gate,progress:report) {
                    parents[e.dst.path] = key
                    if item.status == "目录" {state.directories += 1}
                } else if let stamp = item.stamp {
                    state.finished += 1
                    state.logical += stamp.bytes
                    if item.method != .clone {state.transferred += stamp.bytes}
                }
            } catch is CancellationError { break }
            catch {
                if error.localizedDescription == "克隆不可用，请改用物理复制并重新预检。" {state.needsFallback = true}
                state.failed += 1
                state.note(e.dst.path + " · " + ui.message(error.localizedDescription))
            }
        }
        return state
    }
}
