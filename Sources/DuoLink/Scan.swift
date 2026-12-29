import Darwin
import Foundation

struct ScanStats {
    var single = 0, multi = 0, incomplete = 0, warnings = 0, paths = 0, missing = 0
    var bytes:Int64 = 0
    var total:Int {single+multi}
    mutating func add(_ hit:Hit) {
        if !hit.warning.isEmpty {warnings += 1}
        guard hit.count > 0 else {return}
        if hit.count == 1 {single += 1} else {multi += 1}
        paths += hit.located
        if hit.count > hit.located {incomplete += 1; missing += hit.count-hit.located}
        bytes += hit.size
    }
    init(_ hits:[Hit] = []) {for h in hits {add(h)}}
}

struct ScanReport {
    var hits:[Hit]
    var stats = ScanStats()
    var examined = 0
    var folders = 0
    var seconds = 0.0
}

// Read one directory at a time. Keep only pending subdirectories and matched files.
private final class Scanner {
    let progress:(String)->Void
    var report = ScanReport(hits:[])
    var groups = [Key:Int]()
    var seen = Set<String>()
    var visited = Set<Key>()
    var remaining = 0
    var lastUpdate = ProcessInfo.processInfo.systemUptime
    let ui:AppText
    init(_ progress:@escaping(String)->Void,ui:AppText) {self.progress = progress;self.ui = ui}

    func tick(_ path:String) {
        report.examined += 1
        if report.examined % 128 == 0 {
            let now = ProcessInfo.processInfo.systemUptime
            if report.examined == 128 || now-lastUpdate >= 0.12 {
                progress(ui.format("已检查 %lld 项 · %lld 个文件",report.examined,groups.count)+" · "+(path as NSString).lastPathComponent)
                lastUpdate = now
            }
        }
    }
    func warn(_ path:String,_ message:String) {
        guard seen.insert(path).inserted else {return}
        report.hits.append(Hit(URL(fileURLWithPath:path,isDirectory:false),count:0,size:0,warning:message))
    }
    func add(_ path:String,_ f:Fact, extra:Bool) {
        guard f.key.inode != 0, f.count > 0 else {warn(path,"文件身份或链接数异常");return}
        let index = groups[f.key]
        if extra && index == nil {return}
        guard seen.insert(path).inserted else {return}
        let u = URL(fileURLWithPath:path,isDirectory:false)
        if let i = index {
            if report.hits[i].count != f.count || report.hits[i].located >= f.count {
                report.hits[i].warning = "链接数变化，请刷新"
            }
            if report.hits[i].located < report.hits[i].count {remaining -= 1}
            report.hits[i].paths.append(u)
        } else {
            groups[f.key] = report.hits.count
            report.hits.append(Hit(u,count:f.count,size:f.size))
            remaining += max(0,f.count-1)
        }
    }
    func traverse(_ u:URL, deep:Bool, extra:Bool) {
        let path = u.path
        guard let info = fact(u) else {warn(path,String(cString:strerror(errno)));return}
        if info.cloud || (!info.file && !info.dir) {warn(path,info.cloud ? "云端占位项目，已跳过":"已跳过特殊项目");return}
        if info.file {tick(path); add(path,info,extra:extra);return}
        var pending = [(path,info.key)]
        while !Task.isCancelled, (!extra || remaining>0), let (folder,key) = pending.popLast() {
            autoreleasepool {
                guard !visited.contains(key) else {return}
                let fd = open(folder,O_RDONLY|O_DIRECTORY|O_NOFOLLOW_ANY)
                guard fd >= 0 else {warn(folder,String(cString:strerror(errno)));return}
                var s = stat()
                guard fstat(fd,&s)==0, Fact(s).key==key else {close(fd);warn(folder,"目录已变化");return}
                guard let stream = fdopendir(fd) else {
                    let message = String(cString:strerror(errno))
                    close(fd);warn(folder,message);return
                }
                defer { closedir(stream) }
                if (try? URL(fileURLWithPath:folder,isDirectory:true).resourceValues(forKeys:[.isPackageKey]).isPackage) == true {
                    warn(folder,"已跳过包目录");return
                }
                visited.insert(key)
                report.folders += 1
                let prefix = folder == "/" ? "/" : folder+"/"
                while !Task.isCancelled && (!extra || remaining>0) {
                    errno = 0
                    guard let entry = readdir(stream) else {
                        if errno != 0 {warn(folder,String(cString:strerror(errno)))}
                        break
                    }
                    let length = Int(entry.pointee.d_namlen)
                    let name = withUnsafeBytes(of:&entry.pointee.d_name) {
                        String(bytes:$0.prefix(length),encoding:.utf8)
                    }
                    guard let name else {warn(folder,"文件名无法解码");continue}
                    if name=="." || name==".." {continue}
                    tick(folder)
                    guard fstatat(fd,name,&s,AT_SYMLINK_NOFOLLOW)==0 else {
                        warn(prefix+name,String(cString:strerror(errno)));continue
                    }
                    let f = Fact(s)
                    if f.cloud || f.key.dev != info.key.dev || (!f.dir && !f.file) {
                        warn(prefix+name,f.cloud ? "云端占位项目，已跳过":"已跳过特殊项目")
                    } else if f.dir {
                        if deep {pending.append((prefix+name,f.key))}
                    } else {add(prefix+name,f,extra:extra)}
                }
            }
        }
    }
}

extension Engine {
    func scan(_ inputs:[URL],deep:Bool,scopes:[URL],known:[URL] = []) -> [Hit] {
        report(inputs,deep:deep,scopes:scopes,known:known).hits
    }
    func report(_ inputs:[URL],deep:Bool,scopes:[URL],known:[URL] = [],history:[Job] = []) -> ScanReport {
        let start = ProcessInfo.processInfo.systemUptime
        let scanner = Scanner(progress,ui:ui)
        for u in inputs {
            if Task.isCancelled {break}
            scanner.traverse(u,deep:deep,extra:false)
        }
        func check(_ url:URL) {
            let path = url.path
            guard !scanner.seen.contains(path) else {return}
            scanner.tick(path)
            if let f = fact(url), f.file, !f.cloud {scanner.add(path,f,extra:true)}
        }
        for u in known {
            if Task.isCancelled || scanner.remaining == 0 {break}
            check(u)
        }
        historyLoop: for job in history {
            for item in job.entries {
                if Task.isCancelled || scanner.remaining == 0 {break historyLoop}
                if item.linked {check(item.src); if scanner.remaining>0 { check(item.dst) }}
            }
        }
        if !deep {scanner.visited.removeAll()}
        for u in scopes {
            if Task.isCancelled || scanner.remaining == 0 {break}
            scanner.traverse(u,deep:true,extra:true)
        }
        if !Task.isCancelled {
            if scanner.report.hits.count >= 4096 {progress(ui.format("整理 %lld 项查询结果…",scanner.report.hits.count))}
            var comparisons = 0
            // A cancelled sort leaves an unordered permutation, still valid as partial results.
            try? scanner.report.hits.sort { a,b in
                comparisons += 1
                if comparisons % 1024 == 0 {try Task.checkCancellation()}
                if (a.count==0) != (b.count==0) {return a.count>0}
                return a.id.localizedStandardCompare(b.id) == .orderedAscending
            }
        }
        scanner.report.stats = ScanStats(scanner.report.hits)
        scanner.report.seconds = ProcessInfo.processInfo.systemUptime-start
        return scanner.report
    }
}

extension Hit {
    func matches(filter:Int, search:String) -> Bool {
        switch filter {
        case 1 where count <= 1, 2 where count != 1, 3 where count <= located, 4 where warning.isEmpty:
            return false
        default: break
        }
        return search.isEmpty || id.localizedCaseInsensitiveContains(search) ||
            paths.dropFirst().contains{$0.path.localizedCaseInsensitiveContains(search)}
    }
}

struct QueryRows {
    let rows:[Hit]
    let index:[String:Int]
    init(_ rows:[Hit] = []) {
        self.rows = rows
        index = Dictionary(uniqueKeysWithValues:rows.enumerated().map{($0.element.id,$0.offset)})
    }
    func selection(_ ids:Set<String>) -> [Hit] {
        ids.compactMap{index[$0]}.sorted().map{rows[$0]}
    }
    static func make(_ hits:[Hit],filter:Int, search:String, order:[KeyPathComparator<Hit>]) throws -> QueryRows {
        let text = search.trimmingCharacters(in:.whitespacesAndNewlines)
        var result = try hits.filter { h in
            try Task.checkCancellation()
            return h.matches(filter:filter,search:text)
        }
        if !order.isEmpty {
            var comparisons = 0
            try result.sort { lhs,rhs in
                comparisons += 1
                if comparisons % 512 == 0 {try Task.checkCancellation()}
                for field in order {
                    let comparison = field.compare(lhs,rhs)
                    if comparison != .orderedSame {return comparison == .orderedAscending}
                }
                return false
            }
        }
        try Task.checkCancellation()
        return QueryRows(result)
    }
}
