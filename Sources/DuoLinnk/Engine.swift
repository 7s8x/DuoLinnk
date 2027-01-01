import Foundation
import Darwin

struct Failure: LocalizedError {
    let errorDescription: String?
    init(_ s: String) { errorDescription = s }
}
func systemError(_ path: String) -> Failure { Failure(path + " · " + String(cString: strerror(errno))) }

struct Key: Codable, Hashable {
    let dev: Int32
    let inode: UInt64
}
struct Fact {
    let key: Key
    let kind: mode_t
    let count: Int
    let size: Int64
    let cloud: Bool
    var dir: Bool { kind == S_IFDIR }
    var file: Bool { kind == S_IFREG }
    init(_ s: stat) {
        key = Key(dev:s.st_dev, inode:s.st_ino)
        kind = s.st_mode & S_IFMT
        count = Int(s.st_nlink)
        size = s.st_size
        cloud = s.st_flags & UInt32(SF_DATALESS) != 0
    }
}
func fact(_ u: URL) -> Fact? {
    var s = stat()
    guard lstat(u.path,&s) == 0 else { return nil }
    return Fact(s)
}
func volume(_ u: URL) -> String? {
    try? u.resourceValues(forKeys:[.volumeUUIDStringKey]).volumeUUIDString
}
func inside(_ a:URL,_ b:URL) -> Bool {
    let x = a.path.lowercased(), y = b.path.lowercased()
    return x == y || x.hasPrefix(y == "/" ? "/" : y + "/")
}
struct Hit: Identifiable {
    let id:String
    let name:String
    var located:Int { count == 0 ? 0 : paths.count }
    init(_ u:URL, count:Int, size:Int64, warning:String = "") {
        id = u.path
        name = u.lastPathComponent
        paths = [u]
        self.count = count
        self.size = size
        self.warning = warning
    }
    var paths: [URL]
    var count: Int
    var size: Int64
    var warning = ""
    var state: String { !warning.isEmpty ? warning : paths.count < count ? "未完全定位" : count == 1 ? "单链接" : "已定位" }
}
struct Source: Codable, Hashable {
    let url: URL
    var prefix = ""
}
struct Entry: Codable {
    let src: URL
    let dst: URL
    let key: Key?
    var dir = false
    var result: String
    var check = ""
    var targetDirectoryKey: Key?
    var logicalBytes:Int64?
    var linkBackup:String?
    var conversion:ConversionIntent?
    var conflict: Bool { ["同名冲突","类型冲突","上级目录冲突","占位项目冲突"].contains(result) }
    var linked: Bool { result == "已创建" || result == "已关联" || result == "增量补建" }
}
struct Job: Codable, Identifiable {
    var id = UUID()
    var date = Date()
    let sources: [Source]
    let dest: URL
    let volumeID: String?
    let destKey: Key
    var entries: [Entry] = []
    var status = "预检"
    var skipHidden: Bool?
    var verified: Date?
    var changes: [Entry]?
    var lastRepair: Date?
    var repairCount: Int?
    // Only populated during incremental saves.
    var checkpoint:Range<Int>?
    var name: String { sources.map{$0.url.lastPathComponent}.joined(separator:"、") }
    var files: [Entry] { entries.filter{!$0.dir} }
    var problems: Int { inspection.filter{!$0.check.isEmpty && $0.check != "仍关联" && $0.check != "新增已关联"}.count }
    var summary: String {
        if verified == nil { return "待核验" }
        if inspection.contains(where:{$0.check == "设备离线"}) { return "设备离线" }
        if problems > 0 { return String(problems) + " 项待处理" }
        if files.isEmpty && changes?.isEmpty != false { return "无文件" }
        return "关联正常"
    }
}

final class Engine {
    let progress: (String)->Void
    let ui:AppText
    init(ui:AppText = .chinese, _ progress: @escaping (String)->Void = {_ in}) { self.progress = progress; self.ui = ui }
    func walk(_ root: URL, deep: Bool, skipHidden: Bool = false, descend:(URL)->Bool = {_ in true}, visit:(URL,Fact?,String)->Void) {
        let initial = fact(root)
        if initial?.cloud == true { visit(root,initial,"云端占位项目，已跳过"); return }
        let device = initial?.key.dev
        if let d = initial, d.dir {
            do { close(try directory(root,dev:d.key.dev)) }
            catch { visit(root,nil,error.localizedDescription); return }
        }
        var stack = [root], n = 0
        while let u = stack.popLast(), !Task.isCancelled {
            if skipHidden && u != root && (u.lastPathComponent.hasPrefix(".") || (try? u.resourceValues(forKeys:[.isHiddenKey]).isHidden) == true) { continue }
            n += 1
            if n % 256 == 0 { progress(ui("扫描") + " " + String(n) + " · " + u.lastPathComponent) }
            guard let f = fact(u) else { visit(u,nil,String(cString:strerror(errno))); continue }
            if f.key.dev != device || f.cloud || (!f.dir && !f.file) {
                visit(u,f,f.cloud ? "云端占位项目，已跳过":"已跳过特殊项目"); continue
            }
            if f.dir {
                if !deep && u != root { continue }
                if !descend(u) { continue }
                if (try? u.resourceValues(forKeys:[.isPackageKey]).isPackage) == true {
                    visit(u,f,"已跳过包目录"); continue
                }
                do {
                    let kids = try FileManager.default.contentsOfDirectory(at:u,includingPropertiesForKeys:nil)
                    visit(u,f,"")
                    stack.append(contentsOf:kids.sorted{$0.lastPathComponent.localizedStandardCompare($1.lastPathComponent) == .orderedDescending})
                } catch { visit(u,f,error.localizedDescription) }
            } else { visit(u,f,"") }
        }
    }

    func plan(_ sources:[Source], _ dest:URL, skipHidden:Bool = false, stopOnConflict:Bool = false) throws -> Job {
        try inventory(sources,dest,skipHidden:skipHidden,stopOnConflict:stopOnConflict,links:true)
    }

    // Shared read-only traversal. Copy plans never enter execute(_:save:).
    func inventory(_ sources:[Source], _ dest:URL, skipHidden:Bool, stopOnConflict:Bool, links:Bool) throws -> Job {
        guard !sources.isEmpty, let d = fact(dest), d.dir, !d.cloud, access(dest.path,W_OK|X_OK)==0 else { throw Failure("请选择已下载且可写的目标文件夹") }
        let storage = try StorageCheck.inspect(dest)
        if links { try storage.validateDestination() }
        else if !storage.writable {throw Failure("目标卷只读或目录不可写")}
        let destFD = try directory(dest,dev:d.key.dev)
        defer { close(destFD) }
        var job = Job(sources:sources,dest:dest,volumeID:volume(dest),destKey:d.key)
        job.skipHidden = skipHidden ? true:nil
        var targets = Set<String>(), roots = Set<String>()
        var prefixStates = [String:String]()
        for source in sources {
            let u = source.url
            guard let f = fact(u) else { throw Failure("来源不可用 · " + u.path) }
            guard !f.cloud else {throw Failure("云端占位项目，请先下载 · " + u.path)}
            guard !links || f.key.dev == d.key.dev else { throw StorageCheck.error(EXDEV) }
            close(try directory(f.dir ? u : u.deletingLastPathComponent(),dev:f.key.dev))
            guard !inside(dest,u), u.path != "/", !source.prefix.hasPrefix("/"), !source.prefix.split(separator:"/").contains("..") else { throw Failure("目标不能位于来源内") }
            guard roots.insert(u.path.lowercased()).inserted else { throw Failure("来源重复") }
        }
        // Index each source's ancestors once so multi-selection does not need a pairwise scan.
        var sourceAncestors = Set<String>()
        if !links {
            for source in sources where inside(source.url,dest) {
                var parent = source.url.deletingLastPathComponent()
                while parent.path != "/" && sourceAncestors.insert(parent.path.lowercased()).inserted {
                    parent = parent.deletingLastPathComponent()
                }
            }
        }
        for source in sources {
            let u = source.url
            var ancestor = u.deletingLastPathComponent()
            while ancestor.path != "/" {
                if roots.contains(ancestor.path.lowercased()) { throw Failure("来源目录重叠") }
                ancestor = ancestor.deletingLastPathComponent()
            }
            var base = dest
            var prefixBlocked = false
            for component in source.prefix.split(separator:"/") {
                base.appendPathComponent(String(component))
                let index = base.path.lowercased()
                if let prior = prefixStates[index] {
                    prefixBlocked = prior != "目录" && prior != "合并"
                    continue
                }
                guard targets.insert(index).inserted else {throw Failure("多个来源指向相同目标，请分开创建")}
                let state:String
                var mergeKey:Key?
                if prefixBlocked { state = "上级目录冲突" }
                else if let old = fact(base) { mergeKey = old.key; state = old.cloud ? "占位项目冲突" : old.dir ? "合并" : "类型冲突" }
                else { state = errno == ENOENT ? "目录" : "路径不可用" }
                prefixStates[index] = state
                prefixBlocked = state != "目录" && state != "合并"
                job.entries.append(Entry(src:u,dst:base,key:nil,dir:true,result:state,targetDirectoryKey:state == "合并" ? mergeKey:nil))
            }
            let top = base.appendingPathComponent(u.lastPathComponent)
            if inside(top,u) || inside(u,top) { throw Failure("来源和目标重叠") }
            if !links {
                if sourceAncestors.contains(top.path.lowercased()) {throw Failure("来源和目标重叠")}
                var candidate = top
                while candidate.path != "/" {
                    if roots.contains(candidate.path.lowercased()) {throw Failure("来源和目标重叠")}
                    candidate = candidate.deletingLastPathComponent()
                }
            }
            var duplicate = false
            var blocked = [URL]()
            walk(u,deep:true,skipHidden:skipHidden) { path, f, reason in
                let tail = path.pathComponents.dropFirst(u.pathComponents.count)
                let target = tail.reduce(top){$0.appendingPathComponent($1)}
                if !targets.insert(target.path.lowercased()).inserted { duplicate = true }
                var state = reason
                var mergeKey:Key?
                if prefixBlocked || blocked.contains(where:{inside(target,$0)}) { state = "上级目录冲突" }
                if state.isEmpty, let f {
                    if let old = fact(target) {
                        if old.cloud {state = "占位项目冲突"}
                        else if old.kind != f.kind {state = "类型冲突"}
                        else if f.dir {state = "合并"; mergeKey = old.key}
                        else {state = old.confirmedLink(f) ? "已关联" : "同名冲突"}
                    } else { state = errno == ENOENT ? (f.dir ? "目录" : "待创建") : "路径不可用" }
                }
                if f?.dir == true && ["类型冲突","占位项目冲突","路径不可用"].contains(state) { blocked.append(target) }
                job.entries.append(Entry(src:path,dst:target,key:f?.key,dir:f?.dir ?? false,result:state,targetDirectoryKey:mergeKey,logicalBytes:links && f?.file == true ? f?.size:nil))
            }
            if duplicate { throw Failure("多个来源指向相同目标，请分开创建") }
            try Task.checkCancellation()
        }
        if stopOnConflict, let clash = job.entries.first(where: \.conflict) {
            throw Failure(ui(clash.result)+" · "+ui("已停止预检")+" · "+clash.dst.path)
        }
        return job
    }

    // Pin both parents and reject symlinks anywhere along the path.
    func directory(_ u:URL,dev:Int32) throws -> Int32 {
        let fd = open(u.path,O_RDONLY|O_DIRECTORY|O_NOFOLLOW_ANY)
        guard fd >= 0 else { throw systemError(u.path) }
        var s = stat()
        guard fstat(fd,&s)==0, s.st_dev == dev else { close(fd); throw Failure("目录所在卷已改变") }
        return fd
    }
    private func apply(_ e:inout Entry, parent:Key) throws -> String {
        let dev = parent.dev
        let to = try directory(e.dst.deletingLastPathComponent(),dev:dev)
        defer { close(to) }
        var info = stat()
        guard fstat(to,&info)==0, Fact(info).key == parent, !Fact(info).cloud else { throw Failure("目标目录已变化") }
        let name = e.dst.lastPathComponent
        if e.dir {
            let merging = e.result == "合并"
            if !merging {
                guard mkdirat(to,name,0o755)==0 else { throw systemError(name) }
            }
            guard fstatat(to,name,&info,AT_SYMLINK_NOFOLLOW)==0, Fact(info).dir,
                  !Fact(info).cloud, info.st_dev == dev,
                  !merging || Fact(info).key == e.targetDirectoryKey else { throw Failure("目标目录已变化") }
            e.targetDirectoryKey = Fact(info).key
            return merging ? "合并" : "已建目录"
        }
        let from = try directory(e.src.deletingLastPathComponent(),dev:dev)
        defer { close(from) }
        var s = stat()
        let leaf = e.src.lastPathComponent
        guard fstatat(from,leaf,&s,AT_SYMLINK_NOFOLLOW)==0, Fact(s).file, Fact(s).key == e.key, !Fact(s).cloud else { throw Failure("来源已变化") }
        if e.result == "已关联" {
            guard fstatat(to,name,&info,AT_SYMLINK_NOFOLLOW)==0, !Fact(info).cloud,
                  Fact(s).confirmedLink(Fact(info)) else { throw Failure("目标已变化") }
            return "已关联"
        }
        guard linkat(from,leaf,to,name,0)==0 else { throw StorageCheck.error(errno) }
        guard fstatat(from,leaf,&s,AT_SYMLINK_NOFOLLOW)==0, Fact(s).key == e.key,
              let target = fact(e.dst), Fact(s).confirmedLink(target) else { throw Failure("已写入，身份或链接数异常，请核验") }
        return "已创建"
    }
    func execute(_ plan:Job, control:LinkControl = LinkControl(), save:(Job)throws->Void = {_ in}) throws -> Job {
        var job = plan
        guard let d = fact(plan.dest), d.dir, !d.cloud, d.key == plan.destKey, volume(plan.dest)==plan.volumeID else { throw Failure("目标卷已变化") }
        if !control.approved.isEmpty {
            let inputs = Set(plan.entries.compactMap{$0.key})
            for approval in control.approved.values where inputs.contains(approval.conflict.target.key) {
                throw Failure("来源和目标重叠")
            }
        }
        job.status = "中断"
        try save(job)
        var cursor = 0
        var errors = 0
        var sample = LinkProgress(), next = 0.0
        // Only descend into folders validated or created by this execution.
        var parents = [plan.dest.path:plan.destKey]
        for i in job.entries.indices {
            do {try control.gate.checkpoint()} catch {break}
            let e = job.entries[i]
            let conversion = e.result == "同名冲突" ? control.approved[e.dst.path] : nil
            sample.current = e.src.lastPathComponent
            let now = ProcessInfo.processInfo.systemUptime
            if now >= next {control.update(sample); next = now + 0.12}
            if i % 32 == 0 { progress("\(i + 1)/\(job.entries.count) · \(e.src.lastPathComponent) · \(ui("异常")) \(errors)") }
            if conversion != nil || ["目录","待创建","合并","已关联"].contains(e.result) {
                do {
                    guard let key = parents[e.dst.deletingLastPathComponent().path] else { throw Failure("目标目录已变化") }
                    var item = e
                    if let conversion {
                        item.linkBackup = try convertLink(e,parent:key,comparison:conversion,gate:control.gate) { path, journal in
                            job.entries[i].linkBackup = path
                            job.entries[i].conversion = journal
                            job.checkpoint = cursor..<(i+1)
                            defer { job.checkpoint = nil }
                            try save(job)
                            // Include this row again to persist the publication outcome.
                            cursor = i
                        }
                        item.result = "已创建"
                    } else {item.result = try apply(&item,parent:key)}
                    if item.result == "已创建" {sample.made += 1}
                    if item.result == "已建目录" {sample.directories += 1}
                    if item.result == "已关联" {sample.skipped += 1}
                    job.entries[i] = item
                    if item.dir { parents[item.dst.path] = item.targetDirectoryKey }
                } catch {
                    if let path = job.entries[i].linkBackup, let conversion,
                       fact(URL(fileURLWithPath:path))?.key != conversion.conflict.target.key {
                        job.entries[i].linkBackup = nil
                        job.entries[i].conversion = nil
                    }
                    if error is CancellationError {break}
                    job.entries[i].result = error.localizedDescription
                    sample.failed += 1
                    errors += 1
                }
            } else { errors += 1; sample.skipped += 1 }
            sample.done = i + 1
            if i % 1024 == 1023 {
                job.checkpoint = cursor..<(i+1)
                try save(job)
                job.checkpoint = nil
                cursor = i+1
            }
        }
        control.update(sample)
        job.status = Task.isCancelled ? "已取消" : errors > 0 ? "部分完成" : "成功"
        try save(job)
        return job
    }
    func verify(_ original:Job) throws -> Job {
        var j = original
        let current = volume(j.dest)
        let offline = j.volumeID != nil && current != j.volumeID && !(FileManager.default.mountedVolumeURLs(includingResourceValuesForKeys:[.volumeUUIDStringKey]) ?? []).contains{volume($0)==j.volumeID}
        let destination = fact(j.dest)
        let rootChanged = destination?.key != j.destKey || current != j.volumeID
        if offline || destination?.cloud == true {
            let reason = offline ? "设备离线" : "云端占位项目，暂不核验"
            for i in j.entries.indices {
                try Task.checkCancellation()
                j.entries[i].check = reason
            }
            j.changes = []
            j.verified = Date()
            return j
        }
        let dirs = Dictionary(j.entries.compactMap { e -> (String, Key)? in
            guard e.dir, let key = e.key else { return nil }
            return (e.src.path,key)
        }, uniquingKeysWith:{ first,_ in first })
        let changedSources = j.sources.compactMap { source -> URL? in
            guard let old = dirs[source.url.path],
                  let now = fact(source.url), now.key != old else { return nil }
            return source.url
        }
        var blocked = Set<String>()
        for i in j.entries.indices {
            try Task.checkCancellation()
            let e = j.entries[i]
            if blocked.contains(e.dst.deletingLastPathComponent().path) {
                j.entries[i].check = "上级目录冲突"
                if e.dir { blocked.insert(e.dst.path) }
                continue
            }
            if e.dir {
                j.entries[i].check = ""
                if let target = fact(e.dst) {
                    if !target.dir {j.entries[i].check = "类型冲突"}
                    else if target.cloud {j.entries[i].check = "云端占位项目，暂不核验"}
                    else if target.key.dev != j.destKey.dev || (e.targetDirectoryKey != nil && e.targetDirectoryKey != target.key) {
                        j.entries[i].check = "目标目录已变化"
                    }
                    if !j.entries[i].check.isEmpty {blocked.insert(e.dst.path)}
                }
                continue
            }
            if i % 256 == 0 { progress(ui("核验") + " " + String(i+1) + " / " + String(j.entries.count)) }
            let a = fact(e.src), ea = errno, b = fact(e.dst), eb = errno
            let state:String
            if current != nil && current != j.volumeID { state = "卷已改变" }
            else if (a == nil && ea != ENOENT) || (b == nil && eb != ENOENT) { state = "无法访问" }
            else if a?.cloud == true || b?.cloud == true { state = "云端占位项目，暂不核验" }
            else if a == nil { state = b == nil ? "双方缺失" : "来源缺失" }
            else if b == nil {
                if rootChanged { state = "目标目录不可用" }
                else if changedSources.contains(where:{inside(e.src,$0)}) || a?.file != true || a?.cloud == true || a?.key != e.key { state = "来源已变化" }
                else { state = "目标缺失" }
            }
            else if j.volumeID == nil && a?.key.dev != j.destKey.dev { state = "卷身份未知" }
            else if a?.kind != b?.kind {
                state = "类型冲突"
                if b?.dir == true {blocked.insert(e.dst.path)}
            }
            else if a?.file != true || a?.key != b?.key { state = "身份不同" }
            else if let a, let b, !a.confirmedLink(b) { state = "文件身份或链接数异常" }
            else { state = a?.key.inode == e.key?.inode ? "仍关联" : "关联但已变化" }
            j.entries[i].check = state
        }
        j.changes = rootChanged ? [] : try inspectChanges(j, blocked:blocked)
        if rootChanged {
            for i in j.entries.indices where j.entries[i].dir {
                j.entries[i].check = "目标目录不可用"
            }
        }
        j.verified = Date()
        return j
    }
}
