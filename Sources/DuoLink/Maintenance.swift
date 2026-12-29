import Foundation
import Darwin

extension Entry {
    var targetOnly:Bool { check == "目标额外文件" }
    var candidate: Bool { !dir && (check == "新增文件" || (check == "目标缺失" && linked)) }
    var attention: Bool {
        if !check.isEmpty { return check != "仍关联" && check != "新增已关联" }
        return !linked && !["合并","已建目录"].contains(result)
    }
}
extension Job {
    var inspection:[Entry] { entries + (changes ?? []) }
    var candidates:[Entry] { inspection.filter(\.candidate) }
    var additions:Int { (changes ?? []).filter{$0.check == "新增文件"}.count }
    var extras:Int { (changes ?? []).filter(\.targetOnly).count }

    func matchesHistory(_ query:String, calendar:Calendar = .current, ui:AppText = .chinese) -> Bool {
        let term = query.trimmingCharacters(in:.whitespacesAndNewlines)
        guard !term.isEmpty else {return true}
        let parts = term.split(whereSeparator:{"-/.年月日".contains($0)})
        if let year = parts.first, year.count == 4, parts.count <= 3,
           parts.allSatisfy({Int($0) != nil}) {
            let dateParts = calendar.dateComponents([.year,.month,.day],from:date)
            if zip(parts,[dateParts.year,dateParts.month,dateParts.day]).allSatisfy({Int($0.0) == $0.1}) {return true}
        }
        func contains(_ text:String) -> Bool {text.localizedCaseInsensitiveContains(term)}
        if contains(name) || contains(dest.path) || contains(status) || contains(summary) || contains(ui(status)) || contains(ui.message(summary)) ||
            sources.contains(where:{contains($0.url.path)}) {return true}
        func match(_ e:Entry) -> Bool {
            contains(e.src.path) || contains(e.dst.path) || contains(e.check) || contains(e.result) || contains(ui(e.check)) || contains(ui(e.result))
        }
        for e in entries {
            if Task.isCancelled {return false}
            if match(e) {return true}
        }
        for e in changes ?? [] {
            if Task.isCancelled {return false}
            if match(e) {return true}
        }
        return false
    }
}

struct RepairResult {
    let job: Job
    let count: Int
    let failed: [String]
}

extension Engine {
    // Rebuild the delta on each inspection. Unconfirmed additions never become baseline entries.
    func inspectChanges(_ job:Job, blocked:Set<String>) throws -> [Entry] {
        let recorded = Dictionary(job.entries.map{($0.src.path,$0)},uniquingKeysWith:{a,b in a.dir && a.key == nil ? b:a})
        let tracked = Set(job.entries.map{$0.dst.path})
        var delta = [Entry]()
        for source in job.sources {
            try Task.checkCancellation()
            let root = source.url
            guard let prior = recorded[root.path], prior.dir, prior.key != nil else { continue }
            let top = prior.dst
            guard !blocked.contains(top.path), ["已建目录","合并"].contains(prior.result) else {continue}
            func issue(_ reason:String) {
                delta.append(Entry(src:root,dst:top,key:nil,dir:true,result:"目录检查",check:reason))
            }
            guard let current = fact(root) else { issue(errno == ENOENT ? "来源目录缺失":"无法访问"); continue }
            guard current.dir, current.key.inode == prior.key?.inode, current.key.dev == job.destKey.dev else {
                issue("来源目录已变化"); continue
            }
            var excluded = blocked
            var present = Set<String>()
            let depth = root.pathComponents.count
            func destination(_ path:URL) -> URL {
                path.pathComponents.dropFirst(depth).reduce(top){$0.appendingPathComponent($1,isDirectory:false)}
            }
            walk(root,deep:true,skipHidden:job.skipHidden == true,descend:{ dir in
                let dst = destination(dir)
                if excluded.contains(dst.path) {return false}
                if dir != root, let d = fact(dst), !d.dir || d.cloud || d.key.dev != job.destKey.dev {
                    excluded.insert(dst.path)
                    delta.append(Entry(src:dir,dst:dst,key:nil,dir:true,result:"目录检查",check:d.cloud ? "占位项目冲突" : !d.dir ? "类型冲突" : "目标目录已变化"))
                    return false
                }
                return true
            }) { path,f,reason in
                let dst = destination(path)
                if !reason.isEmpty {
                    excluded.insert(dst.path)
                    delta.append(Entry(src:path,dst:dst,key:f?.key,dir:f?.dir ?? false,result:"跳过",check:reason))
                    return
                }
                guard let f, f.file, recorded[path.path] == nil else { return }
                present.insert(dst.path)
                let state:String
                if let other = fact(dst) {
                    if other.cloud {state = "占位项目冲突"}
                    else if !other.file {state = "类型冲突";excluded.insert(dst.path)}
                    else {state = f.confirmedLink(other) ? "新增已关联":"新增同名冲突"}
                } else {
                    state = errno == ENOENT ? "新增文件":"目标不可用"
                }
                delta.append(Entry(src:path,dst:dst,key:f.key,result:"增量",check:state))
            }
            try Task.checkCancellation()
            // Only inspect the mapped subtree, never siblings in the destination parent.
            guard !excluded.contains(top.path), let target = fact(top), target.dir,
                  target.key.dev == job.destKey.dev, !target.cloud else {continue}
            let topDepth = top.pathComponents.count
            walk(top,deep:true,skipHidden:job.skipHidden == true,descend:{ !excluded.contains($0.path) }) { dst,f,reason in
                guard !excluded.contains(dst.path), !present.contains(dst.path) else {return}
                if reason.isEmpty && (f?.file != true || tracked.contains(dst.path)) {return}
                let src = dst.pathComponents.dropFirst(topDepth).reduce(root){$0.appendingPathComponent($1,isDirectory:false)}
                if !reason.isEmpty {
                    delta.append(Entry(src:src,dst:dst,key:nil,dir:f?.dir ?? false,result:"目标检查",check:reason))
                    return
                }
                guard let f, fact(src) == nil else {return}
                let state = errno == ENOENT ? "目标额外文件" : "来源无法确认"
                delta.append(Entry(src:src,dst:dst,key:f.key,result:"目标检查",check:state))
            }
        }
        try Task.checkCancellation()
        return delta
    }

    func repair(_ original:Job, approved:[Entry], save:(Job)throws->Void = {_ in}) throws -> RepairResult {
        guard !approved.isEmpty else { throw Failure("没有选择文件") }
        let fresh = try verify(original)
        let safe = Dictionary(grouping:fresh.candidates,by:{$0.dst.path})
        let sources = try approved.map { item -> Source in
            guard item.candidate, let matches = safe[item.dst.path], matches.count == 1,
                  let match = matches.first, match.src.path == item.src.path,
                  match.key == item.key, match.check == item.check,
                  item.dst.pathComponents.starts(with:original.dest.pathComponents),
                  item.dst.lastPathComponent == item.src.lastPathComponent else {
                throw Failure("状态已变化，未开始补链。请重新核验 · " + item.dst.path)
            }
            let relative = item.dst.pathComponents.dropFirst(original.dest.pathComponents.count).dropLast()
            return Source(url:item.src,prefix:relative.joined(separator:"/"))
        }
        let p = try plan(sources,original.dest)
        let files = p.files
        guard p.destKey == original.destKey, p.volumeID == original.volumeID,
              files.count == approved.count, zip(files,approved).allSatisfy({ a,b in
                  a.dst.path == b.dst.path && a.key == b.key && a.result == "待创建"
              }) else { throw Failure("预览已过期，请重新核验") }
        try Task.checkCancellation()
        var merged = fresh
        var baseline = Set(merged.entries.map{$0.dst.path})
        var count = 0
        var failures = [String]()
        try save(merged)
        let result = try execute(p)
        // Only trust identities of directories created by this confirmed repair.
        var rebuilt = [String:Key]()
        for item in result.entries where item.dir && item.result == "已建目录" {
            rebuilt[item.dst.path] = item.targetDirectoryKey
        }
        for i in merged.entries.indices where merged.entries[i].dir {
            if let key = rebuilt[merged.entries[i].dst.path] {merged.entries[i].targetDirectoryKey = key}
        }
        for var item in result.files {
            guard item.result == "已创建" else {
                failures.append(item.dst.path + " · " + item.result)
                continue
            }
            count += 1
            if baseline.insert(item.dst.path).inserted {
                item.result = "增量补建"
                merged.entries.append(item)
            }
        }
        merged.changes = nil
        merged.verified = nil
        for i in merged.entries.indices { merged.entries[i].check = "" }
        merged.lastRepair = Date()
        merged.repairCount = count
        try save(merged)
        if !Task.isCancelled {
            do { merged = try verify(merged) } catch is CancellationError {}
            try save(merged)
        }
        return RepairResult(job:merged,count:count,failed:failures)
    }
}

extension Engine {
    func verifyBatch(_ jobs:[Job], save:(Job)throws->Void) throws -> [UUID:Job] {
        var updates = [UUID:Job]()
        for (i,job) in jobs.enumerated() {
            if Task.isCancelled { break }
            progress("\(ui("核验任务")) \(i+1)/\(jobs.count) · \(job.name)")
            do {
                let checked = try verify(job)
                try Task.checkCancellation()
                try save(checked)
                updates[job.id] = checked
            } catch is CancellationError { break }
        }
        return updates
    }
}
