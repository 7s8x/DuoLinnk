import Foundation
import Darwin

@main struct Benchmark {
    static func main() async throws {
        let fm = FileManager.default
        let root = URL(fileURLWithPath:CommandLine.arguments[1],isDirectory:true)
        let source = root.appendingPathComponent("下载")
        let extra = root.appendingPathComponent("媒体库")
        if CommandLine.arguments.contains("--prepare") {
            try fm.createDirectory(at:extra,withIntermediateDirectories:false)
            for n in 0..<100 {
                let sub = source.appendingPathComponent("剧集-\(n)")
                try fm.createDirectory(at:sub,withIntermediateDirectories:true)
                for i in 0..<100 {
                    let f = sub.appendingPathComponent("第\(i)集.mkv")
                    try Data().write(to:f,options:.withoutOverwriting)
                    if i%5==0 { try fm.linkItem(at:f,to:extra.appendingPathComponent("\(n)-\(i)")) }
                }
            }
        }
        let engine = Engine()
        for scopes in [[URL](),[source,extra,extra]] {
            var times = [Double]()
            for _ in 0..<3 {
                try autoreleasepool {
                    let start = ProcessInfo.processInfo.systemUptime
                    let hits = engine.scan([source],deep:true,scopes:scopes)
                    times.append(ProcessInfo.processInfo.systemUptime-start)
                    guard hits.count == 10000, hits.filter({$0.count>1}).count==2000,
                          hits.filter({$0.paths.count==2}).count == (scopes.isEmpty ? 0:2000)
                    else {throw Failure("统计不符")}
                }
            }
            print("scopes",scopes.count,"seconds",times,"median",times.sorted()[1])
        }
        let cancelled = await Task.detached {
            let scanner = Engine { _ in withUnsafeCurrentTask { $0?.cancel() } }
            return scanner.report([source],deep:true,scopes:[extra])
        }.value
        guard cancelled.examined >= 128, cancelled.examined < 10000,
              cancelled.stats.total < 10000 else {throw Failure("取消扫描未生效")}
        print("PASS cancellation at first progress event, examined",cancelled.examined)
        var scanUsage = rusage()
        getrusage(RUSAGE_SELF,&scanUsage)
        print("scan peak RSS bytes",scanUsage.ru_maxrss)
        if CommandLine.arguments.contains("--prepare") {
            enum Simulated: Error { case interruption }
            let dest = root.appendingPathComponent("输出")
            try fm.createDirectory(at:dest,withIntermediateDirectories:false)
            let db = Store(file:root.appendingPathComponent("history.sqlite"))
            let inputs = [Source(url:source)]
            func now() -> Double { ProcessInfo.processInfo.systemUptime }
            let start = now()
            let plan = try engine.plan(inputs,dest)
            let planned = now()
            var checkpoints = 0
            do {
                _ = try engine.execute(plan) { job in
                    try db.save(job)
                    checkpoints += 1
                    if checkpoints == 2 { throw Simulated.interruption }
                }
                throw Failure("未触发中断")
            } catch Simulated.interruption {}
            guard let saved = try db.load().first, saved.status == "中断" else { throw Failure("未恢复历史") }
            let done = saved.files.filter{$0.linked}.count
            let checked = try engine.verify(saved)
            guard done > 0, done < 10000, checked.files.filter({$0.check=="仍关联"}).count == done
            else { throw Failure("检查点与磁盘不一致") }
            let retry = try engine.plan(inputs,dest)
            guard retry.files.filter({$0.result=="已关联"}).count == done else { throw Failure("重复创建") }
            let resumed = now()
            let result = try engine.execute(retry,save:db.save)
            let written = now()
            let final = try engine.verify(result)
            guard result.status == "成功", final.summary == "关联正常",
                  final.files.filter({$0.check=="仍关联"}).count == 10000,
                  try db.load().count == 2 else { throw Failure("恢复后核验失败") }
            print("PASS restored",done,"created",10000-done,"verified 10000")
            print("seconds plan",planned-start,"interrupt+verify+replan",resumed-planned,"resume",written-resumed,"verify+reload",now()-written)
        }
        var usage = rusage()
        getrusage(RUSAGE_SELF,&usage)
        print("peak RSS bytes",usage.ru_maxrss)
    }
}
