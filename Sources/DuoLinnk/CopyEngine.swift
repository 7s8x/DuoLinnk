import Foundation
import Darwin
import CryptoKit

enum CopyMode: String, Codable, CaseIterable { case smart = "智能复制", physical = "物理复制", clone = "仅 APFS 克隆" }
enum CopyMethod: String, Codable { case rsync = "rsync"; case clone = "APFS 克隆", native = "系统复制", stream = "直接读写" }

struct CopyStamp: Equatable, Codable {
    let key: Key
    let bytes, seconds, nanos: Int64
    init(_ s: stat) {
        key = Fact(s).key
        bytes = s.st_size
        seconds = Int64(s.st_mtimespec.tv_sec)
        nanos = Int64(s.st_mtimespec.tv_nsec)
    }
}

struct CopyItem: Codable {
    var entry: Entry
    var stamp: CopyStamp?
    var method: CopyMethod?
    var conflict:CopyConflict?
    var status: String
    var skipped: Bool { method == nil && status != "目录" && status != "合并" }
}

struct CopyPlan: Identifiable, Codable {
    var id = UUID()
    var options:CopyOptions?
    var rsync:RsyncTool?
    var network:Bool?
    var networkDestination:Bool?
    var verify = false
    var resume = false
    var retry = false
    var persist = false
    var recovery = false
    var savedBytes:Int64 = 0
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
    var hasStreams = false
    var blocked: String?
    func fits(_ available:Int64?) -> Bool { available.map {writes - savedBytes <= $0} ?? true }
    var ready: Bool { blocked == nil && (count > 0 || folders > 0) }
    var title: String { sources.first!.url.lastPathComponent + (sources.count > 1 ? " +\(sources.count-1)" : "") + " → " + dest.lastPathComponent }
    var reason: String {
        if let blocked { return blocked }
        if count == 0 { return folders > 0 ? "仅创建空目录结构" : "没有可复制的项目" }
        if rsync != nil {return "rsync 按文件传输，完成后校验。不支持文件内续传。"}
        if network == true {return "网络共享 · 大文件分块传输，不自动切换远程协议。"}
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
    var retries = 0, verified = 0
    var checking = false
    var needsFallback = false
    var notes = [String]()
    var backups = [String]()
    var backupTargets = [String]()
    var remaining = 0
    var recoveryStatus:String?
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

    func capacity(_ dest:URL) -> Int64? {
        (try? FileManager.default.attributesOfFileSystem(forPath:dest.path)[.systemFreeSize] as? NSNumber)?.int64Value
    }

    func planCopy(_ sources:[Source], to dest:URL, mode:CopyMode, attributes:Bool = true, skipHidden:Bool = false, options:CopyOptions = CopyOptions(), history:TransferStore? = nil) throws -> CopyPlan {
        let tree = try inventory(sources,dest,skipHidden:skipHidden,stopOnConflict:false,links:false)
        var plan = CopyPlan(sources:sources,dest:dest,root:tree.destKey,volumeID:tree.volumeID,
                            mode:mode,attributes:attributes,skipHidden:skipHidden,free:capacity(dest))
        plan.options = options
        let storage = try StorageCheck.inspect(dest)
        var networkDevices = Set<dev_t>()
        if CopyPolicy.network(storage) {networkDevices.insert(tree.destKey.dev)}
        var inspected:Set<dev_t> = [tree.destKey.dev]
        for source in sources {
            guard let info = fact(source.url), inspected.insert(info.key.dev).inserted else {continue}
            let folder = info.dir ? source.url : source.url.deletingLastPathComponent()
            if CopyPolicy.network(try StorageCheck.inspect(folder)) {networkDevices.insert(info.key.dev)}
        }
        plan.network = !networkDevices.isEmpty
        plan.networkDestination = networkDevices.contains(tree.destKey.dev)
        if let executable = options.rsyncPath {
            guard mode == .smart else {throw Failure("rsync 仅支持智能复制模式")}
            plan.rsync = try RsyncTool.probe(executable)
        }
        let apfs = (try? dest.resourceValues(forKeys:[.volumeSupportsFileCloningKey]).volumeSupportsFileCloning) == true
            && storage.format.uppercased().contains("APFS") && !networkDevices.contains(tree.destKey.dev)
        for entry in tree.entries {
            try Task.checkCancellation()
            var item = CopyItem(entry:entry,status:entry.result)
            if entry.result == "目录" { plan.folders += 1 }
            if entry.result == "已关联" { item.status = "同一文件，已跳过" }
            if entry.result == "待创建" || entry.result == "同名冲突" {
                var s = stat()
                guard lstat(entry.src.path,&s) == 0, Fact(s).key == entry.key, Fact(s).file, !Fact(s).cloud
                else { throw Failure("来源已变化") }
                let same = s.st_dev == tree.destKey.dev
                let clone = same && apfs && !StorageCheck.isSyncPath(dest) && !StorageCheck.isSyncPath(entry.src)
                item.stamp = CopyStamp(s)
                if !clone {plan.canClone = false}
                let method = CopyPolicy.method(mode,clone:clone,size:s.st_size,network:networkDevices.contains(s.st_dev) || networkDevices.contains(tree.destKey.dev),rsync:plan.rsync != nil)
                if entry.result == "同名冲突" {
                    let conflict = try classifyCopy(entry,source:CopyStamp(s),method:method,options:options,history:history,root:plan.root)
                    item.conflict = conflict
                    item.status = conflict.classification
                } else if method == nil {
                    item.status = "不可克隆"
                    plan.blocked = "仅克隆要求所有待复制文件位于同一支持克隆的 APFS 卷。"
                } else {
                    item.method = method
                    if method == .stream {plan.hasStreams = true}
                    item.status = options.incremental ? "新增文件" : "待复制"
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

    private func writeCopy(_ item:CopyItem, parent:Key, plan:CopyPlan, gate:CopyGate, event:inout TransferEvent, store:TransferStore?, progress:(Int64,Int64,Bool)->Void) throws -> Key? {
        let e = item.entry, path = e.dst.deletingLastPathComponent(), name = e.dst.lastPathComponent
        let to = try directory(path,dev:parent.dev)
        defer { close(to) }
        try checkParent(to,parent,path)
        var s = stat()
        if e.dir {
            if let key = e.key {
                guard let src = fact(e.src), src.key == key, src.dir, !src.cloud else {throw Failure("来源已变化")}
            }
            if item.status == "目录", mkdirat(to,name,0o755) != 0 { throw CopyIOError(name) }
            guard fstatat(to,name,&s,AT_SYMLINK_NOFOLLOW) == 0, Fact(s).dir, !Fact(s).cloud,
                  s.st_dev == parent.dev, item.status == "目录" || Fact(s).key == e.targetDirectoryKey
            else { throw Failure("目标目录已变化") }
            return Fact(s).key
        }
        guard let stamp = item.stamp, let method = item.method else {throw Failure("来源已变化")}
        let input = open(e.src.path,O_RDONLY|O_NOFOLLOW_ANY|O_NONBLOCK)
        guard input >= 0 else {throw CopyIOError(e.src.path)}
        defer { close(input) }
        func unchanged() -> Bool {
            var current = stat()
            return fstat(input,&current) == 0 && Fact(current).file && !Fact(current).cloud
                && CopyStamp(current) == stamp && fact(e.src)?.key == stamp.key
        }
        guard unchanged() else {throw Failure("来源已变化")}
        let replace = item.conflict?.replace == true
        if replace {
            guard !plan.recovery, fstatat(to,name,&s,AT_SYMLINK_NOFOLLOW) == 0, Fact(s).file,
                  !Fact(s).cloud, CopyStamp(s) == item.conflict?.target, Fact(s).key != stamp.key else {throw Failure("目标已变化")}
        } else {
            guard fstatat(to,name,&s,AT_SYMLINK_NOFOLLOW) != 0, errno == ENOENT else {throw Failure("目标已变化")}
        }
        let checkpoint = event.partial
        let temp = method == .rsync ? "payload" : (checkpoint?.name ?? ".duolinnk-" + UUID().uuidString + ".partial")
        if let cp = checkpoint {
            guard plan.resume, method == .stream, cp.parent == parent, cp.length >= 0, cp.length <= stamp.bytes,
                  temp.hasPrefix(".duolinnk-"), temp.hasSuffix(".partial"), !temp.contains("/"),
                  UUID(uuidString:String(temp.dropFirst(10).dropLast(8))) != nil else {throw Failure("续传文件不匹配")}
        }
        var stage:RsyncStage?
        defer {
            if let stage, !stage.finish(in:to) {
                event.residue = path.appendingPathComponent(stage.folder).path
            }
        }
        let output: Int32
        if method == .rsync {
            guard let tool = plan.rsync else {throw Failure("rsync 不可用")}
            let payload = try tool.stage(source:e.src,parent:path,directory:to,gate:gate)
            stage = payload
            output = payload.file
        } else if method == .clone {
            guard fclonefileat(input,to,temp,0) == 0 else {
                if plan.mode == .smart && [ENOTSUP,EXDEV,EINVAL,ENOSYS].contains(errno) {
                    throw Failure("克隆不可用，请改用物理复制并重新预检。")
                }
                throw CopyIOError(name)
            }
            output = openat(to,temp,O_RDONLY|O_NOFOLLOW|O_NONBLOCK)
        } else if checkpoint != nil {
            output = openat(to,temp,O_RDWR|O_NOFOLLOW|O_NONBLOCK)
        } else {
            output = openat(to,temp,O_CREAT|O_EXCL|O_RDWR|O_NOFOLLOW,0o600)
        }
        guard output >= 0 else { throw CopyIOError(temp) }
        defer { close(output) }
        guard fstat(output,&s) == 0, Fact(s).file, Fact(s).key != stamp.key else {throw Failure("目标已变化")}
        let owned = Fact(s).key
        guard s.st_nlink == 1, !Fact(s).cloud, checkpoint == nil || checkpoint?.key == owned else {throw Failure("续传文件不匹配")}
        let existingLength = s.st_size
        let tempParent = stage?.directory ?? to
        var committed = false
        defer {
            var tmp = stat()
            if !committed && event.partial == nil && fstatat(tempParent,temp,&tmp,AT_SYMLINK_NOFOLLOW) == 0 && Fact(tmp).key == owned && tmp.st_nlink == 1 {
                unlinkat(tempParent,temp,0)
            }
        }
        if checkpoint != nil {
            // Never let two recovery runs write through the same partial file.
            guard flock(output,LOCK_EX|LOCK_NB) == 0 else {throw CopyIOError(name)}
        }
        switch method {
        case .clone, .rsync: break
        case .native:
            guard fcopyfile(input,output,nil,copyfile_flags_t(COPYFILE_DATA)) == 0 else {throw CopyIOError(name)}
        case .stream:
            let durable = plan.resume && store != nil && !replace
            var hash = SHA256()
            var offset:Int64 = 0
            if durable && checkpoint == nil && stamp.bytes >= 8*1024*1024 {
                guard flock(output,LOCK_EX|LOCK_NB) == 0 else {throw CopyIOError(name)}
                var initial = event
                initial.partial = PartialCopy(name:temp,key:owned,parent:parent,length:0,digest:Data(hash.finalize()))
                try store?.save(initial,plan.id,e.dst)
                event = initial
            }
            if let cp = checkpoint {
                guard existingLength >= cp.length, existingLength <= stamp.bytes else {throw Failure("续传文件不匹配")}
                progress(0,0,true)
                hash = try copyHash(input,length:cp.length,gate:gate)
                guard Data(hash.finalize()) == cp.digest,
                      try digest(output,cp.length,gate) == cp.digest else {throw Failure("续传校验失败")}
                guard lseek(input,cp.length,SEEK_SET) == cp.length,
                      lseek(output,cp.length,SEEK_SET) == cp.length else {throw CopyIOError(name)}
                offset = cp.length
                progress(offset,0,false)
            }
            try streamCopy(input,output,stamp.bytes,gate,offset:offset) { done, buffer in
                if durable {
                    hash.update(bufferPointer:buffer)
                    if done - (event.partial?.length ?? 0) >= 8*1024*1024 || done == stamp.bytes {
                        guard fsync(output) == 0 else {throw CopyIOError(name)}
                        var updated = event
                        updated.partial = PartialCopy(name:temp,key:owned,parent:parent,length:done,digest:Data(hash.finalize()))
                        try store?.save(updated,plan.id,e.dst)
                        event = updated
                    }
                }
                progress(done,done-offset,false)
            }
        }
        try gate.checkpoint()
        if method != .clone {
            // Preserve extended attributes (including quarantine) independently of the data path.
            guard fcopyfile(input,output,nil,copyfile_flags_t(COPYFILE_XATTR)) == 0 else {throw CopyIOError(name)}
            guard fsync(output) == 0 else { throw CopyIOError(name) }
        }
        try gate.checkpoint()
        if plan.verify || replace || method == .rsync || event.hash != nil {
            progress(stamp.bytes,method == .clone ? 0 : stamp.bytes - (checkpoint?.length ?? 0),true)
            let sourceHash = try digest(input,stamp.bytes,gate)
            guard item.conflict?.sourceHash == nil || item.conflict?.sourceHash == sourceHash else {throw Failure("来源已变化")}
            guard event.hash == nil || event.hash == sourceHash,
                  try digest(output,stamp.bytes,gate) == sourceHash else {throw Failure("SHA-256 校验失败")}
            event.hash = sourceHash
        }
        guard unchanged() else {throw Failure("来源已变化")}
        try checkParent(to,parent,path)
        guard fstatat(tempParent,temp,&s,AT_SYMLINK_NOFOLLOW) == 0, Fact(s).key == owned, s.st_size == stamp.bytes,
              Fact(s).file, s.st_nlink == 1 else {throw Failure("目标已变化")}
        if method != .clone && plan.attributes {
            guard fstat(input,&s) == 0, fchmod(output,s.st_mode & 0o777) == 0,
                  futimens(output,[s.st_atimespec,s.st_mtimespec]) == 0 else { throw CopyIOError(name) }
        }
        // Exclusive publication is essential even if the destination was absent at preflight.
        if let conflict = item.conflict, replace {
            let backup = try publishReplacement(conflict,to:to,path:path,name:name,temp:temp,tempParent:tempParent,gate:gate,prepare:{ proposed in
                var intent = event
                intent.pendingBackup = proposed
                try store?.save(intent,plan.id,e.dst)
                event = intent
            }) {
                try checkParent(to,parent,path)
                guard unchanged() else {throw Failure("来源已变化")}
                guard fstatat(tempParent,temp,&s,AT_SYMLINK_NOFOLLOW) == 0, Fact(s).key == owned,
                      s.st_size == stamp.bytes, s.st_nlink == 1 else {throw Failure("目标已变化")}
            }
            event.backup = backup
            event.pendingBackup = nil
        } else if renameatx_np(tempParent,temp,to,name,UInt32(RENAME_EXCL)) != 0 {
            let code = errno
            guard Self.canPublishExclusively(code,network:(plan.networkDestination ?? plan.network) == true) else {
                throw CopyIOError(name,code:code)
            }
            if let free = capacity(path), free < stamp.bytes {throw Failure("目标空间不足")}
            progress(stamp.bytes,stamp.bytes - (checkpoint?.length ?? 0),true)
            let expected = try event.hash ?? digest(input,stamp.bytes,gate)
            let finished = try publishExclusive(output,to:to,name:name,source:input,stamp:stamp,
                attributes:plan.attributes,expected:expected,gate:gate) {
                try checkParent(to,parent,path)
                guard unchanged() else {throw Failure("来源已变化")}
            }
            event.hash = expected
            event.baseline = CopyBaseline(source:e.src.path,input:stamp,output:finished,hash:expected)
            event.partial = nil
            // The pinned stage remains ours and is removed by the identity-checked defer.
            return nil
        }
        if fstat(output,&s) == 0 {
            event.baseline = CopyBaseline(source:e.src.path,input:stamp,output:CopyStamp(s),hash:event.hash)
        }
        committed = true
        event.partial = nil
        return nil
    }

    static func canPublishExclusively(_ code:Int32,network:Bool) -> Bool {
        network && [ENOTSUP,EOPNOTSUPP,ENOSYS].contains(code)
    }

    // Some SMB mounts reject RENAME_EXCL. Never emulate it with stat + plain rename.
    // Only write through a descriptor returned by exclusive creation. The final
    // name can be visible during this step, so verify both its identity and bytes.
    func publishExclusive(_ staged:Int32, to parent:Int32, name:String, source:Int32,
                          stamp:CopyStamp, attributes:Bool, expected:Data, gate:CopyGate,
                          validate:() throws -> Void) throws -> CopyStamp {
        try gate.checkpoint()
        try validate()
        guard lseek(staged,0,SEEK_SET) == 0 else {throw CopyIOError(name)}
        let fd = openat(parent,name,O_RDWR|O_CREAT|O_EXCL|O_NOFOLLOW,0o600)
        guard fd >= 0 else {
            if errno == EEXIST {throw Failure("目标已变化")}
            throw CopyIOError(name)
        }
        defer {close(fd)}
        var s = stat()
        guard fstat(fd,&s) == 0, Fact(s).file, s.st_nlink == 1, s.st_size == 0 else {throw Failure("目标已变化")}
        let key = Fact(s).key
        func stillOwned() -> Bool {
            var current = stat()
            return fstatat(parent,name,&current,AT_SYMLINK_NOFOLLOW) == 0 &&
                Fact(current).key == key && Fact(current).file && current.st_nlink == 1
        }
        var complete = false
        defer {if !complete && stillOwned() {unlinkat(parent,name,0)}}
        try streamCopy(staged,fd,stamp.bytes,gate,offset:0) {_,_ in }
        guard fcopyfile(source,fd,nil,copyfile_flags_t(COPYFILE_XATTR)) == 0 else {throw CopyIOError(name)}
        guard fsync(fd) == 0 else {throw CopyIOError(name)}
        guard try digest(fd,stamp.bytes,gate) == expected else {throw Failure("SHA-256 校验失败")}
        // On SMB, flushing after futimens can reset mtime to the server's write time.
        if attributes {
            guard fstat(source,&s) == 0, fchmod(fd,s.st_mode & 0o777) == 0,
                  futimens(fd,[s.st_atimespec,s.st_mtimespec]) == 0 else {throw CopyIOError(name)}
        }
        try gate.checkpoint()
        try validate()
        guard fstat(fd,&s) == 0, s.st_size == stamp.bytes, stillOwned() else {throw Failure("目标已变化")}
        complete = true
        return CopyStamp(s)
    }

    private func streamCopy(_ input:Int32,_ output:Int32,_ size:Int64,_ gate:CopyGate,offset start:Int64,_ progress:(Int64,UnsafeRawBufferPointer)throws->Void) throws {
        let buffer = UnsafeMutableRawPointer.allocate(byteCount:1024*1024,alignment:16)
        defer {buffer.deallocate()}
        var done = start
        while done < size {
            try gate.checkpoint()
            let n = read(input,buffer,Int(min(1024*1024,size-done)))
            if n < 0 && errno == EINTR {continue}
            if n < 0 {throw CopyIOError("读取失败")}
            guard n > 0 else {throw Failure("来源已变化")}
            var offset = 0
            while offset < n {
                let written = write(output,buffer.advanced(by:offset),n-offset)
                if written < 0 && errno == EINTR {continue}
                guard written > 0 else {throw CopyIOError("写入失败")}
                offset += written
            }
            done += Int64(n)
            try progress(done,UnsafeRawBufferPointer(start:buffer,count:n))
        }
    }

    func copy(_ plan:CopyPlan, gate:CopyGate = CopyGate(), store:TransferStore? = nil,
              update:(CopyProgress)->Void = {_ in}) throws -> CopyProgress {
        guard plan.ready else {throw Failure(plan.reason)}
        let log = plan.persist ? store : nil
        if plan.persist && log == nil {throw Failure("复制历史不可用")}
        if !plan.recovery {try log?.start(plan)}
        var summary = TransferRecord(plan)
        if plan.recovery, let log {
            guard let original = try log.list().first(where:{$0.id == plan.id}) else {throw Failure("复制历史不可用")}
            summary = original
            summary.status = "复制中断"
            summary.checkedAt = nil
            summary.checkedCount = nil
            summary.checkedIssues = nil
            try log.save(summary)
        }
        do {
            var result = try transfer(plan,gate:gate,store:log,update:update)
            summary.status = Task.isCancelled ? "已取消" : result.failed > 0 ? "复制有错误" : plan.recovery ? "补传完成" : "复制完成"
            if summary.status == "补传完成", let log {
                if let review = try? reviewCopy(plan.id,store:log,strict:false) {
                    result.remaining = review.plan.items.filter {
                        !$0.skipped && !["目录","大小相同，未校验"].contains(review.states[$0.entry.dst.path] ?? "")
                    }.count
                    if result.remaining > 0 {summary.status = "部分补传"}
                } else {summary.status = Task.isCancelled ? "已取消" : "补传待核验"}
                result.recoveryStatus = summary.status
            }
            summary.retries += result.retries
            summary.verified = result.verified
            summary.detail = result.notes.first ?? ""
            do {try log?.save(summary)} catch {
                result.failed += 1
                result.notes.insert(ui("复制历史读写失败"),at:0)
            }
            return result
        } catch {
            summary.detail = error.localizedDescription
            try log?.save(summary)
            throw error
        }
    }

    private func transfer(_ plan:CopyPlan, gate:CopyGate, store:TransferStore?, update:(CopyProgress)->Void) throws -> CopyProgress {
        guard let root = fact(plan.dest), root.key == plan.root, root.dir, !root.cloud,
              volume(plan.dest) == plan.volumeID else {throw Failure("目标卷已变化")}
        if !plan.fits(capacity(plan.dest)) {throw Failure("目标空间不足")}
        let events = plan.recovery ? try store?.events(plan.id) ?? [:] : [:]
        var parents = [plan.dest.path:plan.root], state = CopyProgress()
        var next = 0.0
        for item in plan.items {
            do {try gate.checkpoint()} catch {break}
            let e = item.entry
            if item.skipped {continue}
            var event = events[e.dst.path] ?? TransferEvent()
            event.residue = nil
            defer {
                if let residue = event.residue {
                    state.failed += 1
                    state.notes.insert(ui("请检查 rsync 暂存目录")+" · "+residue,at:0)
                }
            }
            let previous = event.partial?.length ?? 0
            state.file = e.src.lastPathComponent
            state.method = item.method?.rawValue ?? item.status
            func report(_ delta:Int64,_ sent:Int64,_ checking:Bool) {
                let now = ProcessInfo.processInfo.systemUptime
                guard now >= next || (checking && delta >= 1024*1024) || (plan.resume && delta > 0 && delta % (8*1024*1024) == 0) || (delta >= 1024*1024 && delta == item.stamp?.bytes) else {return}
                next = now + 0.15
                var snapshot = state
                snapshot.logical += delta
                snapshot.transferred += sent
                snapshot.checking = checking
                update(snapshot)
            }
            report(0,0,false)
            if Task.isCancelled {break}
            do {
                guard let parent = parents[e.dst.deletingLastPathComponent().path] else {throw Failure("目标目录已变化")}
                let key = try withCopyRetry(limit:plan.retry ? 2:0,gate:gate,retry:{ _ in
                    state.retries += 1
                    event.attempts += 1
                    update(state)
                }) {
                    try writeCopy(item,parent:parent,plan:plan,gate:gate,event:&event,store:store,progress:report)
                }
                if let key {
                    parents[e.dst.path] = key
                    event.folder = key
                    if item.status == "目录" {state.directories += 1}
                } else if let stamp = item.stamp {
                    state.finished += 1
                    state.logical += stamp.bytes
                    if item.method != .clone {state.transferred += stamp.bytes - previous}
                    if event.hash != nil {state.verified += 1}
                    if let backup = event.backup {
                        state.backups.append(backup)
                        state.backupTargets.append(e.dst.path)
                    }
                }
                event.completed = true
                event.failure = nil
            } catch is CancellationError { break }
            catch {
                if error.localizedDescription == "克隆不可用，请改用物理复制并重新预检。" {state.needsFallback = true}
                state.failed += 1
                event.failure = error.localizedDescription
                state.note(e.dst.path + " · " + ui.message(error.localizedDescription))
            }
            do {try store?.save(event,plan.id,e.dst)} catch {
                state.failed += 1
                state.notes.insert(ui("复制历史读写失败"),at:0)
                break
            }
        }
        return state
    }
}
