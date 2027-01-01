import Foundation
import SQLite3

final class EngineTests {
    let fm = FileManager.default
    let root = URL(fileURLWithPath:"/private/tmp").appendingPathComponent("DuoTest-"+UUID().uuidString)
    let engine = Engine()
    func dir(_ name:String) throws -> URL {
        let u = root.appendingPathComponent(name)
        try fm.createDirectory(at:u,withIntermediateDirectories:true)
        return u
    }
    func file(_ name:String) throws -> URL {
        let u = root.appendingPathComponent(name)
        try Data(name.utf8).write(to:u,options:.withoutOverwriting)
        return u
    }
    func testReplacedParents() throws {
        let src = try dir("src"), dst = try dir("dst")
        for name in ["merged","new","safe"] {
            _ = try dir("src/"+name)
            _ = try file("src/"+name+"/file")
        }
        let existing = try dir("dst/src/merged")
        let plan = try engine.plan([Source(url:src)],dst)
        try fm.moveItem(at:existing,to:root.appendingPathComponent("saved"))
        _ = try dir("dst/src/merged")
        _ = try dir("dst/src/new")
        let result = try engine.execute(plan)
        XCTAssertEqual(result.status,"部分完成")
        for name in ["merged","new"] {
            XCTAssertTrue(fact(dst.appendingPathComponent("src/"+name+"/file")) == nil)
        }
        XCTAssertEqual(result.files.filter{$0.linked}.count,1)
        let single = try file("root-file")
        let direct = try engine.plan([Source(url:single)],dst)
        let changed = try engine.execute(direct) { job in
            if job.status == "中断" {
                try self.fm.moveItem(at:dst,to:self.root.appendingPathComponent("old"))
                _ = try self.dir("dst")
            }
        }
        XCTAssertEqual(changed.files.first?.result,"目标目录已变化")
        XCTAssertTrue(fact(dst.appendingPathComponent("root-file")) == nil)
    }
    func testInterrupted() throws {
        let src = try dir("src"), dst = try dir("dst")
        _ = try file("src/test")
        let p = try engine.plan([Source(url:src)],dst)
        let db = Store(file:root.appendingPathComponent("interrupted.db"))
        XCTAssertThrowsError(try engine.execute(p){ j in try db.save(j); throw Failure("stop") })
        XCTAssertEqual(try db.load().first?.status,"中断")
        let later = try dir("other")
        try fm.createSymbolicLink(at:dst.appendingPathComponent("src"),withDestinationURL:later)
        let result = try engine.execute(p)
        XCTAssertEqual(result.status,"部分完成")
        XCTAssertTrue(fact(later.appendingPathComponent("test")) == nil)
    }
    func testCancel() async throws {
        let src = try dir("a"), dst = try dir("b")
        for i in 0..<80 { _ = try file("a/" + String(i)) }
        let p = try engine.plan([Source(url:src)],dst)
        let task = Task.detached {
            try Engine { text in
                if text.hasPrefix("33/") { withUnsafeCurrentTask { $0?.cancel() } }
            }.execute(p)
        }
        let j = try await task.value
        XCTAssertEqual(j.status,"已取消")
        XCTAssertTrue(j.files.contains{$0.result == "已创建"})
        XCTAssertTrue(j.files.contains{$0.result == "待创建"})
    }
    func testScan() throws {
        let a = try dir("下载/节目"), b = try dir("媒体"), c = try dir("精选")
        let u = try file("下载/节目/=1,2.mkv")
        for d in [b,c] { try fm.linkItem(at:u,to:d.appendingPathComponent("link")) }
        let hits = engine.scan([a],deep:true,scopes:[b,b])
        XCTAssertEqual(hits.first?.count,3)
        XCTAssertEqual(hits.first?.paths.count,2)
        XCTAssertTrue(csv(hits,scope:"A",date:Date()).contains("'=1,2"))
        XCTAssertEqual(engine.scan([u],deep:true,scopes:[b,c]).first?.paths.count,3)
        XCTAssertTrue(engine.scan([a.deletingLastPathComponent()],deep:false,scopes:[]).isEmpty)
    }
    func testHistory() throws {
        let src = try dir("A"), dst = try dir("B")
        _ = try dir("A/empty")
        let u = try file("A/a")
        let db = Store(file:root.appendingPathComponent("test.db"))
        let p = try engine.plan([Source(url:src)],dst)
        let j = try engine.execute(p,save:db.save)
        XCTAssertEqual(try db.load().first?.id,j.id)
        let target = dst.appendingPathComponent("A/a")
        XCTAssertEqual(fact(u)?.key,fact(target)?.key)
        XCTAssertTrue(fact(dst.appendingPathComponent("A/empty"))?.dir == true)
        XCTAssertEqual(try engine.plan(j.sources,dst).files.first?.result,"已关联")
        XCTAssertEqual(try engine.verify(j).summary,"关联正常")
        try fm.moveItem(at:target,to:root.appendingPathComponent("saved"))
        XCTAssertEqual(try engine.verify(j).files.first?.check,"目标缺失")
        _ = try file("B/A/a")
        XCTAssertEqual(try engine.verify(j).files.first?.check,"身份不同")
        XCTAssertEqual(try engine.plan(j.sources,dst).files.first?.result,"同名冲突")
        try db.forget(j.id)
        XCTAssertTrue(try db.load().isEmpty)
        XCTAssertEqual(try Data(contentsOf:target),Data("B/A/a".utf8))
    }
    func testGuardrails() throws {
        let src = try dir("A"), dst = try dir("B"), child = try dir("A/child")
        let u = try file("A/a")
        XCTAssertThrowsError(try engine.plan([Source(url:src)],child))
        XCTAssertThrowsError(try engine.plan([Source(url:src),Source(url:u)],dst))
        let p = try engine.plan([Source(url:u)],dst)
        _ = try file("B/a")
        XCTAssertEqual(try engine.execute(p).status,"部分完成")
        XCTAssertEqual(fact(u)?.count,1)
        try fm.createSymbolicLink(at:src.appendingPathComponent("loop"),withDestinationURL:src)
        XCTAssertEqual(engine.scan([src],deep:true,scopes:[]).count,2)
    }
}

func XCTAssertTrue(_ value:Bool,line:Int = #line) { precondition(value,"failed at \(line)") }
func XCTAssertEqual<T:Equatable>(_ a:T,_ b:T,line:Int = #line) { precondition(a==b,"\(a) != \(b) at \(line)") }
func XCTAssertThrowsError<T>(_ block:@autoclosure ()throws->T) {
    do { _ = try block(); fatalError("expected rejection") } catch {}
}
@main struct Runner {
    static func main() async throws {
        // Simulate a local rsync that has published its payload but has not exited yet.
        if CommandLine.arguments.count == 4, CommandLine.arguments[1] == "--",
           CommandLine.arguments[2].hasSuffix("/stage-fixture"), CommandLine.arguments[3].hasSuffix("/payload") {
            let output = URL(fileURLWithPath:CommandLine.arguments[3])
            try Data("payload".utf8).write(to:output,options:.withoutOverwriting)
            if try Data(contentsOf:URL(fileURLWithPath:CommandLine.arguments[2])) == Data("foreign".utf8) {
                try Data("keep".utf8).write(to:output.deletingLastPathComponent().appendingPathComponent("other"),options:.withoutOverwriting)
            }
            try await Task.sleep(nanoseconds:500_000_000)
            return
        }
        if CommandLine.arguments.count == 3 && CommandLine.arguments[1] == "--checkpoint-child" {
            let root = URL(fileURLWithPath:CommandLine.arguments[2])
            let db = try TransferStore(root.appendingPathComponent("child.sqlite"))
            var plan = try Engine().planCopy([Source(url:root.appendingPathComponent("input"))],to:root.appendingPathComponent("crash"),mode:.physical)
            plan.persist = true
            plan.resume = true
            plan.verify = true
            _ = try Engine().copy(plan,store:db) { progress in
                if progress.logical == 8*1024*1024 { _exit(27) }
            }
            throw Failure("Checkpoint never reached")
        }
        try await EngineTests().testStageCancellation()
        try EngineTests().testLinkConversion()
        try EngineTests().testLinkRecovery()
        try EngineTests().testResolvedConversion()
        try await EngineTests().testPausedLinkCancellation()
        try EngineTests().testRecoveryFaults()
        try await EngineTests().testCopies()
        try await EngineTests().testReliableCopy()
        try EngineTests().testIncremental()
        try EngineTests().testExclusiveUpload()
        let config = ReleaseCheck.configuration()
        XCTAssertTrue(config.urlCredentialStorage == nil && config.urlCache == nil && config.httpCookieStorage == nil && !config.httpShouldSetCookies)
        let release = #"{"tag_name":"v1.0.0","draft":false,"prerelease":false}"#
        XCTAssertEqual(try ReleaseCheck.stableTag(status:200,data:Data(release.utf8)),"v1.0.0")
        for code in [403,404,429,503] {
            XCTAssertThrowsError(try ReleaseCheck.stableTag(status:code,data:Data(release.utf8)))
        }
        for bad in ["{}",release.replacingOccurrences(of:"false",with:"true"),release.replacingOccurrences(of:"1.0.0",with:"1.0.0-beta")] {
            XCTAssertThrowsError(try ReleaseCheck.stableTag(status:200,data:Data(bad.utf8)))
        }
        for name in ["owner/repo?x=1","owner/repo#test","owner/repo/other","owner/repo"+String(UnicodeScalar(10))] {
            var prefs = Preferences()
            prefs.repository = name
            XCTAssertTrue(prefs.releaseURL == nil)
        }
        print("PASS private update session, strict repository, stable version and HTTP errors")
        try EngineTests().testLanguages080()
        try EngineTests().testHistory070()
        try EngineTests().testConflicts070()
        print("PASS v0.7.0 target-only scope, repair exclusion, dates, history search, type and parent conflicts")
        try EngineTests().testStorage()
        print("PASS storage: local link probe, collisions, changed root, simulated external, network and cloud metadata")
        try await EngineTests().testQuery030()
        print("PASS directory dedup, shallow search, history shortcut, summary, alias filter, sorting, CSV and cancellation")
        try EngineTests().testSettings()
        print("PASS settings, hidden files, stop on conflict, import validation, deduplication, rollback and expiration")
        try await EngineTests().testBatch()
        print("PASS batch, batch cancellation, interrupted repair recovery")
        try EngineTests().testDelta()
        try EngineTests().testChanged()
        try EngineTests().testSingle()
        print("PASS incremental, selective repair, persistence, replacement and conflict, scope")
        try EngineTests().testReplacedParents()
        print("PASS replaced root, changed merge folder, raced mkdir and unaffected sibling")
        try EngineTests().testInterrupted()
        try await EngineTests().testCancel()
        try EngineTests().testScan()
        try EngineTests().testHistory()
        try EngineTests().testGuardrails()
        print("PASS cancellation, interruption, symlink race, scan, history, guardrails")
    }
}

extension EngineTests {
    func testLanguages080() throws {
        let resources = URL(fileURLWithPath:fm.currentDirectoryPath).appendingPathComponent("Resources")
        func table(_ language:String) throws -> [String:String] {
            let file = resources.appendingPathComponent(language+".lproj/Localizable.strings")
            let data = try Data(contentsOf:file)
            let dict = try PropertyListSerialization.propertyList(from:data,format:nil) as! [String:String]
            let lines = String(decoding:data,as:UTF8.self).split(separator:"\n").filter{$0.hasPrefix("\"")}
            XCTAssertEqual(lines.count,dict.count)
            return dict
        }
        let cn = try table("zh-Hans"), en = try table("en")
        XCTAssertEqual(Set(cn.keys),Set(en.keys))
        for (key,value) in en {
            XCTAssertTrue(!value.isEmpty)
            XCTAssertEqual(value.components(separatedBy:"%lld").count,key.components(separatedBy:"%lld").count)
            XCTAssertTrue(value.range(of:"[一-鿿]",options:.regularExpression) == nil)
        }
        let english = AppText(locale:Locale(identifier:"en-US"),resources:resources)
        let chinese = AppText(locale:Locale(identifier:"zh-Hans"),resources:resources)
        XCTAssertEqual(english("Finder"),"Finder")
        XCTAssertEqual(chinese("Finder"),"访达")
        XCTAssertEqual(english.message("3 项待处理"),"3 to review")
        XCTAssertEqual(english.message("来源不可用 · /测试/新增文件"),"Source unavailable · /测试/新增文件")
        let src = try dir("input"),dst = try dir("output")
        let path = try file("input/目标缺失.txt")
        let verified = try engine.verify(engine.execute(engine.plan([Source(url:src)],dst)))
        XCTAssertTrue(verified.matchesHistory("Verified",ui:english))
        XCTAssertEqual(verified.files.first?.check,"仍关联")
        let hits = engine.scan([path],deep:false,scopes:[dst])
        let report = csv(hits,scope:"local",date:Date(),ui:english)
        XCTAssertTrue(report.contains("Confirmed path") && report.contains("Found") && report.contains("目标缺失.txt"))
        print("PASS bilingual resources, \(en.count) matching keys, placeholders, translated search, CSV and original paths")
    }

    func testDelta() throws {
        let src = try dir("剧集"), dst = try dir("媒体")
        let first = try file("剧集/01")
        _ = try file("剧集/02")
        let db = Store(file:root.appendingPathComponent("v2.db"))
        let original = try engine.execute(engine.plan([Source(url:src)],dst))
        let oldData = try JSONEncoder().encode(original)
        XCTAssertTrue(!String(decoding:oldData,as:UTF8.self).contains("changes"))
        let old = try JSONDecoder().decode(Job.self,from:oldData)
        for i in ["01","02"] {
            try fm.moveItem(at:dst.appendingPathComponent("剧集/"+i),to:root.appendingPathComponent("keep"+i))
        }
        _ = try file("媒体/剧集/02")
        _ = try dir("剧集/字幕")
        let sub = try file("剧集/字幕/03.srt")
        _ = try file("剧集/04")
        _ = try file("媒体/剧集/04")
        let a = try engine.verify(old)
        XCTAssertEqual(a.additions,1)
        XCTAssertEqual(a.candidates.count,2)
        XCTAssertTrue(fact(dst.appendingPathComponent("剧集/字幕")) == nil)
        XCTAssertEqual(a.files.first{$0.src.lastPathComponent=="02"}?.check,"身份不同")
        let missing = a.candidates.filter{$0.check=="目标缺失"}
        let b = try engine.repair(a,approved:missing,save:db.save)
        XCTAssertEqual(b.count,1)
        XCTAssertEqual(fact(first)?.count,3)
        XCTAssertEqual(fact(sub)?.count,1)
        XCTAssertEqual(b.job.candidates.count,1)
        let c = try engine.repair(b.job,approved:b.job.candidates,save:db.save)
        XCTAssertEqual(c.count,1)
        XCTAssertEqual(fact(sub)?.key,fact(dst.appendingPathComponent("剧集/字幕/03.srt"))?.key)
        XCTAssertEqual(try db.load().count,1)
        let reloaded = try db.load()[0]
        XCTAssertEqual(reloaded.id,original.id)
        XCTAssertEqual(try engine.verify(reloaded).candidates.count,0)
        XCTAssertEqual(try Data(contentsOf:dst.appendingPathComponent("剧集/02")),Data("媒体/剧集/02".utf8))
        XCTAssertThrowsError(try engine.repair(a,approved:missing))
    }
    func testChanged() throws {
        let src = try dir("s"), dst = try dir("d")
        let initial = try engine.execute(engine.plan([Source(url:src)],dst))
        let new = try file("s/new")
        let checked = try engine.verify(initial)
        XCTAssertEqual(checked.candidates.count,1)
        try fm.moveItem(at:new,to:root.appendingPathComponent("saved"))
        _ = try file("s/new")
        XCTAssertThrowsError(try engine.repair(checked,approved:checked.candidates))
        let again = try engine.verify(initial)
        _ = try file("d/s/new")
        XCTAssertThrowsError(try engine.repair(again,approved:again.candidates))
        XCTAssertEqual(fact(new)?.count,1)
    }
    func testSingle() throws {
        _ = try dir("s")
        let u = try file("s/a"), dst = try dir("d")
        let job = try engine.execute(engine.plan([Source(url:u,prefix:"top/nested")],dst))
        _ = try file("s/b")
        let target = dst.appendingPathComponent("top/nested/a")
        try fm.moveItem(at:target,to:root.appendingPathComponent("keep"))
        let checked = try engine.verify(job)
        XCTAssertEqual(checked.additions,0)
        XCTAssertEqual(checked.candidates.count,1)
        try fm.moveItem(at:u,to:root.appendingPathComponent("old"))
        _ = try file("s/a")
        XCTAssertEqual(try engine.verify(job).candidates.count,0)
        XCTAssertThrowsError(try engine.repair(checked,approved:checked.candidates))
        XCTAssertTrue(fact(target)==nil)
    }
}

extension EngineTests {
    func testBatch() async throws {
        let dst = try dir("target")
        let db = Store(file:root.appendingPathComponent("batch.db"))
        let jobs = try ["one","two"].map{ name in
            try engine.execute(engine.plan([Source(url:try file(name))],dst),save:db.save)
        }
        let partial = try await Task.detached {
            let e = Engine { text in
                if text.contains("2/2 · two") { withUnsafeCurrentTask{$0?.cancel()} }
            }
            return try e.verifyBatch(jobs,save:db.save)
        }.value
        XCTAssertEqual(partial.count,1)
        XCTAssertEqual(try db.load().filter{$0.verified != nil}.count,1)
        XCTAssertEqual(try engine.verifyBatch(jobs,save:db.save).count,2)
        XCTAssertEqual(try db.load().filter{$0.verified != nil}.count,2)
        let task = try dir("new")
        let start = try engine.execute(engine.plan([Source(url:task)],dst))
        for i in 0..<60 { _ = try file("new/"+String(i)) }
        let ready = try engine.verify(start)
        let repaired = try await Task.detached {
            let e = Engine { s in
                if s.hasPrefix("33/") { withUnsafeCurrentTask{$0?.cancel()} }
            }
            return try e.repair(ready,approved:ready.candidates,save:db.save)
        }.value
        XCTAssertTrue(repaired.count>0 && repaired.count<60)
        let restored = try db.load().first{$0.id == ready.id}!
        XCTAssertEqual(try engine.verify(restored).candidates.count,60-repaired.count)
    }
}

extension EngineTests {
    func testSettings() throws {
        let s = try dir("s"),d = try dir("d")
        _ = try file("s/.hidden")
        _ = try file("s/normal")
        _ = try dir("s/.secret")
        _ = try file("s/.secret/test")
        let roots = [Source(url:s)]
        let p = try engine.plan(roots,d,skipHidden:true)
        XCTAssertEqual(p.files.count,1)
        XCTAssertEqual(try engine.plan(roots,d).files.count,3)
        var j = try engine.execute(p)
        XCTAssertEqual(try engine.verify(j).additions,0)
        _ = try file("s/conflict")
        _ = try file("d/s/conflict")
        XCTAssertThrowsError(try engine.plan(roots,d,stopOnConflict:true))
        XCTAssertEqual(try engine.plan(roots,d).files.filter{$0.result=="同名冲突"}.count,1)
        let db = Store(file:root.appendingPathComponent("history.db"))
        j.date = Date(timeIntervalSince1970:0)
        j = try engine.verify(j)
        let data = try Archive(jobs:[j,j]).encode()
        let rows = try Archive.read(data,excluding:[])
        XCTAssertEqual(rows.count,1)
        XCTAssertTrue(rows.first?.verified == nil)
        XCTAssertEqual(try Archive.read(data,excluding:[j.id]).count,0)
        var bad = j
        bad.entries.append(Entry(src:s,dst:root.appendingPathComponent("outside"),key:nil,result:"已创建"))
        XCTAssertThrowsError(try Archive.read(Archive(jobs:[bad]).encode(),excluding:[]))
        try db.batch(insert:rows)
        XCTAssertEqual(try db.load().count,1)
        var copy = j; copy.id=UUID()
        XCTAssertThrowsError(try db.batch(insert:[copy,j]))
        XCTAssertEqual(try db.load().count,1)
        var prefs = Preferences()
        XCTAssertTrue(prefs.expired(rows).isEmpty)
        prefs.days=30
        prefs.skipHidden=true; prefs.start=2; prefs.folders=[s.path]
        XCTAssertEqual(Preferences.key,"DuoLink.settings.1")
        XCTAssertEqual(Archive(jobs:[]).format,"DuoLink.macOS.1")
        XCTAssertTrue(Store().file.path.hasSuffix("/DuoLink/tasks.sqlite"))
        XCTAssertEqual(prefs.releaseURL?.absoluteString,"https://api.github.com/repos/7s8x/DuoLinnk/releases/latest")
        prefs.repository="example/repo"
        XCTAssertEqual(prefs.releaseURL?.host,"api.github.com")
        XCTAssertEqual(Preferences.version("v0.2.1"),[0,2,1])
        let restored = try JSONDecoder().decode(Preferences.self,from:JSONEncoder().encode(prefs))
        XCTAssertEqual(prefs,restored)
        try db.batch(forget:prefs.expired(rows).map(\.id))
        XCTAssertTrue(try db.load().isEmpty)
        XCTAssertEqual(fact(s.appendingPathComponent("normal"))?.count,2)
    }
}

extension EngineTests {
    func testQuery030() async throws {
        let input = try dir("Download"), nested = try dir("Download/Sub"), extra = try dir("Library")
        let a = try file("Download/episode2")
        _ = try file("Download/episode10")
        _ = try file("Download/Sub/one")
        let linked = extra.appendingPathComponent("Alias")
        try fm.linkItem(at:a,to:linked)
        try fm.linkItem(at:a,to:nested.appendingPathComponent("other"))
        try fm.createSymbolicLink(at:input.appendingPathComponent("loop"),withDestinationURL:input)
        let r = engine.report([input,nested,input],deep:true,scopes:[input,nested,extra,extra])
        XCTAssertEqual(r.stats.total,3)
        XCTAssertEqual(r.stats.paths,5)
        XCTAssertEqual(r.stats.single,2)
        XCTAssertEqual(r.stats.multi,1)
        XCTAssertEqual(r.stats.warnings,1)
        XCTAssertEqual(r.folders,3)
        XCTAssertEqual(r.stats.missing,0)
        XCTAssertEqual(r.hits.first?.name,"episode2")
        let shallow = engine.report([input],deep:false,scopes:[input])
        XCTAssertEqual(shallow.stats.total,2)
        XCTAssertEqual(shallow.stats.missing,1)
        XCTAssertEqual(shallow.stats.incomplete,1)
        let known = engine.report([input],deep:true,scopes:[extra],known:[linked,linked])
        XCTAssertEqual(known.folders,2)
        XCTAssertEqual(known.stats.paths,5)
        let filtered = try QueryRows.make(r.hits,filter:1,search:"ALIAS",order:[])
        XCTAssertEqual(filtered.rows.count,1)
        XCTAssertEqual(filtered.rows[0].located,3)
        let desc = try QueryRows.make(r.hits,filter:2,search:"",order:[KeyPathComparator(\Hit.size,order:.reverse)])
        XCTAssertEqual(desc.rows.first?.name,"episode10")
        XCTAssertEqual(desc.selection(Set(desc.rows.map(\.id))).count,2)
        let out = csv(desc.rows,scope:"preview",date:Date()).components(separatedBy:"\r\n")
        XCTAssertTrue(out[1].contains("episode10"))
        XCTAssertEqual(out.count,3)
        XCTAssertEqual(try QueryRows.make(r.hits,filter:4,search:"",order:[]).rows.count,1)
        for n in 0..<132 { _ = try file("Download/\(n)") }
        let partial = await Task.detached {
            let e = Engine{_ in withUnsafeCurrentTask{$0?.cancel()}}
            return e.report([input],deep:true,scopes:[extra])
        }.value
        XCTAssertTrue(partial.examined>0 && partial.examined<135)
        XCTAssertEqual(partial.folders,1)
    }
}

extension EngineTests {
    func testStorage() throws {
        let base = try dir("probe")
        let check = try StorageCheck.inspect(base)
        let name = "DuoLinnk-Test-" + UUID().uuidString
        XCTAssertThrowsError(try check.test(folder:"../escape"))
        try check.test(folder:name)
        XCTAssertThrowsError(try check.test(folder:name))
        let sample = base.appendingPathComponent(name)
        let hits = engine.scan([sample],deep:true,scopes:[])
        XCTAssertEqual(hits.count,1)
        XCTAssertEqual(hits.first?.located,2)
        XCTAssertEqual(hits.first?.count,2)
        let dest = try dir("reconnected")
        var reconnected = try engine.execute(engine.plan([Source(url:sample)],dest))
        for i in reconnected.entries.indices {reconnected.entries[i].check = "设备离线"}
        XCTAssertEqual(try engine.verify(reconnected).summary,"关联正常")
        try fm.moveItem(at:base,to:root.appendingPathComponent("kept"))
        _ = try dir("probe")
        XCTAssertThrowsError(try check.test(folder:"DuoLinnk-Test-"+UUID().uuidString))
        XCTAssertTrue(try fm.contentsOfDirectory(atPath:base.path).isEmpty)

        func mock(_ local:Bool, _ supports:Bool?, locked:Bool = false) -> StorageCheck {
            StorageCheck(root:base,identity:check.identity,uuid:nil,format:"mock",
                         local:local,internalDisk:false,readOnly:locked,hardLinks:supports,writable:!locked)
        }
        XCTAssertEqual(mock(true,true).kind,"外接磁盘")
        try mock(true,true).validateDestination()
        XCTAssertThrowsError(try mock(true,false).validateDestination())
        XCTAssertEqual(mock(false,nil).kind,"网络卷")
        try mock(false,nil).validateDestination()
        XCTAssertThrowsError(try mock(false,true,locked:true).validateDestination())
        XCTAssertTrue(StorageCheck.isSyncPath(base.appendingPathComponent("Library/CloudStorage/OneDrive-Test",isDirectory:true)))
        XCTAssertTrue(StorageCheck.isSyncPath(base.appendingPathComponent("Library/Mobile Documents/iCloud",isDirectory:true)))
        for (code,reason) in [(EXDEV,"跨卷"),(ENOTSUP,"不支持"),(EPERM,"拒绝"),(ETIMEDOUT,"连接中断"),(EROFS,"只读")] {
            XCTAssertTrue(StorageCheck.error(code).localizedDescription.contains(reason))
        }
        var s = stat()
        s.st_mode = S_IFREG
        s.st_ino = 77
        s.st_nlink = 2
        let original = Fact(s)
        s.st_flags = UInt32(SF_DATALESS)
        XCTAssertTrue(Fact(s).cloud && !Fact(s).confirmedLink(original))
        s.st_flags = 0
        s.st_nlink = 1
        XCTAssertTrue(!Fact(s).confirmedLink(original))
        s.st_nlink = 2
        s.st_dev += 1
        XCTAssertTrue(!Fact(s).confirmedLink(original))
    }
}

extension EngineTests {
    func testHistory070() throws {
        let src = try dir("Source"), dst = try dir("Out")
        let old = try file("Source/old")
        let linked = try file("Source/linked")
        let job = try engine.execute(engine.plan([Source(url:src)],dst,skipHidden:true))
        try fm.moveItem(at:old,to:root.appendingPathComponent("kept"))
        _ = try dir("Out/Source/Bonus")
        let extra = try file("Out/Source/Bonus/Trailer.txt")
        let prior = fact(extra)
        _ = try file("Out/Source/.hidden")
        _ = try file("Out/unrelated")
        _ = try file("Source/new")
        _ = try file("Source/clash")
        _ = try file("Out/Source/clash")
        _ = try dir("Source/newFolder")
        _ = try file("Out/Source/newFolder")
        let outside = try dir("other")
        _ = try file("other/ignored")
        try fm.createSymbolicLink(at:dst.appendingPathComponent("Source/alias"),withDestinationURL:outside)
        var checked = try engine.verify(job)
        XCTAssertEqual(checked.extras,1)
        XCTAssertEqual(checked.inspection.filter(\.targetOnly).first?.dst.path,extra.path)
        XCTAssertEqual(checked.files.first{$0.src.path==old.path}?.check,"来源缺失")
        XCTAssertEqual(checked.candidates.count,1)
        XCTAssertTrue(checked.inspection.contains{$0.check=="新增同名冲突"})
        XCTAssertTrue(checked.inspection.contains{$0.check=="类型冲突"})
        XCTAssertThrowsError(try engine.repair(checked,approved:checked.inspection.filter(\.targetOnly)))
        let fixed = try engine.repair(checked,approved:checked.candidates)
        XCTAssertEqual(fixed.count,1)
        XCTAssertEqual(fixed.job.extras,1)
        XCTAssertEqual(fact(extra)?.key,prior?.key)
        XCTAssertEqual(fact(extra)?.count,1)
        XCTAssertTrue(try Data(contentsOf:extra) == Data("Out/Source/Bonus/Trailer.txt".utf8))
        var calendar = Calendar(identifier:.gregorian)
        calendar.timeZone = TimeZone(secondsFromGMT:28800)!
        checked.date = calendar.date(from:DateComponents(year:2024,month:2,day:29,hour:0,minute:5))!
        for term in ["2024","2024/2","2024-02-29","2024年2月29日","TRAILER.txt","目标额外文件","Bonus/Trailer"] {
            XCTAssertTrue(checked.matchesHistory(term,calendar:calendar))
        }
        XCTAssertTrue(!checked.matchesHistory("2024-03-01",calendar:calendar))
        let db = Store(file:root.appendingPathComponent("history070.db"))
        try db.save(checked)
        XCTAssertEqual(try db.load().first?.extras,1)
        let single = try engine.execute(engine.plan([Source(url:linked)],dst))
        XCTAssertEqual(try engine.verify(single).extras,0)
        let mapped = dst.appendingPathComponent("Source")
        try fm.moveItem(at:mapped,to:root.appendingPathComponent("previous"))
        _ = try dir("Out/Source")
        _ = try file("Out/Source/unrelated")
        let switched = try engine.verify(job)
        XCTAssertEqual(switched.extras,0)
        XCTAssertEqual(switched.candidates.count,0)
        XCTAssertTrue(switched.inspection.contains{$0.check=="目标目录已变化"})
        try fm.moveItem(at:mapped,to:root.appendingPathComponent("unrelated-dir"))
        let missing = try engine.verify(job)
        XCTAssertTrue(!missing.candidates.isEmpty)
        let rebuilt = try engine.repair(missing,approved:missing.candidates)
        XCTAssertTrue(!rebuilt.job.inspection.contains{$0.check=="目标目录已变化"})
        XCTAssertTrue(rebuilt.job.files.contains{$0.src == linked && $0.check=="仍关联"})
    }

    func testConflicts070() throws {
        let src = try dir("Source"), dst = try dir("Out")
        _ = try dir("Source/sub")
        _ = try file("Source/sub/child")
        _ = try file("Source/asDir")
        _ = try file("Source/same")
        _ = try file("Source/ok")
        _ = try dir("Out/Source/asDir")
        _ = try file("Out/Source/asDir/unrelated")
        _ = try file("Out/Source/same")
        let protected = try file("Out/Source/sub")
        let sources = [Source(url:src)]
        let plan = try engine.plan(sources,dst)
        XCTAssertEqual(plan.entries.filter{$0.result=="类型冲突"}.count,2)
        XCTAssertEqual(plan.entries.filter{$0.result=="同名冲突"}.count,1)
        XCTAssertEqual(plan.entries.filter{$0.result=="上级目录冲突"}.count,1)
        XCTAssertThrowsError(try engine.plan(sources,dst,stopOnConflict:true))
        let result = try engine.verify(engine.execute(plan))
        XCTAssertEqual(result.files.first{$0.src.lastPathComponent=="ok"}?.check,"仍关联")
        XCTAssertEqual(result.entries.filter{$0.check=="类型冲突"}.count,2)
        XCTAssertEqual(result.extras,0)
        XCTAssertTrue(!result.inspection.contains{$0.dst.lastPathComponent == "unrelated"})
        XCTAssertEqual(try Data(contentsOf:protected),Data("Out/Source/sub".utf8))
        let single = try file("solo")
        let mapped = [Source(url:single,prefix:"Source/sub")]
        XCTAssertEqual(try engine.plan(mapped,dst).files.first?.result,"上级目录冲突")
        XCTAssertThrowsError(try engine.plan(mapped,dst,stopOnConflict:true))
    }
}

extension EngineTests {
    func testCopies() async throws {
        XCTAssertEqual(Engine.copyMethod(mode:.smart,cloneAvailable:false,size:42),.native)
        XCTAssertEqual(Engine.copyMethod(mode:.smart,cloneAvailable:false,size:20*1024*1024),.stream)
        XCTAssertEqual(Engine.copyMethod(mode:.physical,cloneAvailable:true,size:42),.stream)
        XCTAssertTrue(Engine.copyMethod(mode:.clone,cloneAvailable:false,size:42) == nil)
        let src = try dir("copy"), dst = try dir("target")
        let a = try file("copy/example"), b = try file("copy/conflict")
        _ = try dir("copy/empty")
        _ = try dir("target/copy")
        let dup = try file("target/copy/conflict")
        try fm.createSymbolicLink(at:src.appendingPathComponent("symlink"),withDestinationURL:a)
        let p = try engine.planCopy([Source(url:src)],to:dst,mode:.physical)
        XCTAssertEqual(p.skipped,2)
        XCTAssertEqual(p.count,1)
        XCTAssertTrue(!p.fits(0) && p.fits(p.writes))
        XCTAssertThrowsError(try engine.planCopy([Source(url:src),Source(url:dup)],to:dst,mode:.smart))
        XCTAssertEqual(p.items.compactMap(\.method),[.stream])
        let out = dst.appendingPathComponent("copy/example")
        XCTAssertTrue(fact(out) == nil)
        let result = try engine.copy(p)
        XCTAssertEqual(result.finished,1)
        XCTAssertTrue(fact(dst.appendingPathComponent("copy/empty"))?.dir == true)
        XCTAssertEqual(try Data(contentsOf:dup),Data("target/copy/conflict".utf8))
        XCTAssertTrue(fact(a)?.key != fact(out)?.key)
        XCTAssertEqual(try Data(contentsOf:out),try Data(contentsOf:a))
        XCTAssertThrowsError(try engine.planCopy([Source(url:src)],to:src,mode:.smart))
        let clone = try engine.planCopy([Source(url:a)],to:dst,mode:.clone)
        if clone.ready {
            XCTAssertEqual(clone.clones,1)
            let copied = try engine.copy(clone)
            XCTAssertEqual(copied.finished,1)
            let copy = dst.appendingPathComponent("example")
            XCTAssertTrue(fact(copy)?.key != fact(a)?.key)
            try Data("changed".utf8).write(to:copy)
            XCTAssertEqual(try Data(contentsOf:a),Data("copy/example".utf8))
        } else { XCTAssertThrowsError(try engine.copy(clone)) }
        var native = try engine.planCopy([Source(url:b)],to:dst,mode:.smart)
        native.items[0].method = .native
        XCTAssertEqual(try engine.copy(native).finished,1)
        XCTAssertEqual(try engine.copy(native).failed,1)
        let changed = try file("changed")
        let stale = try engine.planCopy([Source(url:changed)],to:dst,mode:.physical)
        try Data("larger than original".utf8).write(to:changed)
        XCTAssertEqual(try engine.copy(stale).failed,1)
        let big = root.appendingPathComponent("big")
        try Data(repeating:9,count:3*1024*1024).write(to:big)
        let cancel = try engine.planCopy([Source(url:big)],to:dst,mode:.physical)
        let run = Task.detached {
            try Engine().copy(cancel) { _ in withUnsafeCurrentTask { $0?.cancel() } }
        }
        let stopped = try await run.value
        XCTAssertEqual(stopped.finished,0)
        XCTAssertTrue(try fm.contentsOfDirectory(atPath:dst.path).allSatisfy{!$0.hasSuffix(".partial") && $0 != "big"})
        let gate = CopyGate()
        let target = dst.appendingPathComponent("big")
        let writing = Task.detached {
            try Engine().copy(cancel,gate:gate) { p in
                if p.logical > 0 { gate.setPaused(true) }
            }
        }
        // The stream is paused before the exclusive rename.
        for _ in 0..<500 where !gate.isPaused {try await Task.sleep(nanoseconds:10_000_000)}
        XCTAssertTrue(gate.isPaused)
        XCTAssertTrue(fact(target) == nil)
        try Data("keep".utf8).write(to:target,options:.withoutOverwriting)
        gate.setPaused(false)
        let raced = try await writing.value
        XCTAssertEqual(raced.failed,1)
        XCTAssertEqual(try Data(contentsOf:target),Data("keep".utf8))
        let fresh = try dir("fresh")
        let stream = try engine.planCopy([Source(url:big)],to:fresh,mode:.physical)
        let complete = try engine.copy(stream)
        XCTAssertEqual(complete.transferred,Int64(3*1024*1024))
        XCTAssertEqual(try Data(contentsOf:big),try Data(contentsOf:fresh.appendingPathComponent("big")))
        let interrupted = try dir("interrupted")
        let inFlight = try engine.planCopy([Source(url:big)],to:interrupted,mode:.physical)
        let cancelled = try await Task.detached {
            try Engine().copy(inFlight) { p in if p.logical > 0 {withUnsafeCurrentTask { $0?.cancel() }} }
        }.value
        XCTAssertEqual(cancelled.finished,0)
        XCTAssertTrue(try fm.contentsOfDirectory(atPath:interrupted.path).isEmpty)
        try fm.moveItem(at:dst,to:root.appendingPathComponent("elsewhere"))
        _ = try dir("target")
        XCTAssertThrowsError(try engine.copy(cancel))
        print("PASS copy preflight, stream, native, clone availability, collisions, cancellation and stale identities")
    }
}

extension EngineTests {
    func testReliableCopy() async throws {
        let src = try dir("input"), dst = try dir("output")
        let file = src.appendingPathComponent("movie")
        let data = Data(repeating:77,count:10*1024*1024+17)
        try data.write(to:file)
        let db = root.appendingPathComponent("copies.sqlite")
        let target = dst.appendingPathComponent("input/movie")
        func interrupt(_ destination:URL) async throws -> UUID {
            var pending = try engine.planCopy([Source(url:src)],to:destination,mode:.physical)
            pending.resume = true
            pending.persist = true
            pending.verify = true
            let p = pending
            let result = try await Task.detached {
                try Engine().copy(p,store:TransferStore(db)) { progress in
                    if progress.logical >= 8*1024*1024 {withUnsafeCurrentTask{$0?.cancel()}}
                }
            }.value
            XCTAssertEqual(result.finished,0)
            return p.id
        }
        let crash = try dir("crash")
        let child = Process()
        child.executableURL = URL(fileURLWithPath:CommandLine.arguments[0])
        child.arguments = ["--checkpoint-child",root.path]
        try child.run()
        child.waitUntilExit()
        XCTAssertEqual(child.terminationStatus,27)
        let crashDB = try TransferStore(root.appendingPathComponent("child.sqlite"))
        let original = try crashDB.list().first!
        XCTAssertEqual(original.status,"复制中断")
        let restart = try engine.reviewCopy(original.id,store:crashDB,strict:false)
        let recovered = try engine.copy(restart.selection(restart.eligible),store:crashDB)
        XCTAssertEqual(recovered.transferred,Int64(data.count-8*1024*1024))
        XCTAssertEqual(try Data(contentsOf:crash.appendingPathComponent("input/movie")),data)
        print("PASS actual process exit after checkpoint, independent process recovery")
        let id = try await interrupt(dst)
        XCTAssertTrue(fact(target) == nil)
        let store = try TransferStore(db)
        let check = try engine.reviewCopy(id,store:store,strict:false)
        XCTAssertEqual(check.resumed[target.path],Int64(8*1024*1024))
        let remaining = try check.selection(check.eligible)
        let restored = try engine.copy(remaining,store:store)
        XCTAssertEqual(restored.finished,1)
        XCTAssertEqual(restored.verified,1)
        XCTAssertEqual(restored.transferred,Int64(data.count - 8*1024*1024))
        XCTAssertEqual(try Data(contentsOf:target),data)
        let verified = try engine.reviewCopy(id,store:store,strict:true)
        XCTAssertEqual(verified.states[target.path],"校验通过")
        XCTAssertTrue(verified.eligible.isEmpty)
        try fm.moveItem(at:target,to:root.appendingPathComponent("moved"))
        let missing = try engine.reviewCopy(id,store:store,strict:false)
        XCTAssertEqual(missing.eligible,[target.path])
        let repaired = try engine.copy(missing.selection(missing.eligible),store:store)
        XCTAssertEqual(repaired.verified,1)
        XCTAssertEqual(try Data(contentsOf:target),data)
        let bad = try FileHandle(forWritingTo:target)
        try bad.write(contentsOf:Data([1]))
        try bad.close()
        let mismatch = try engine.reviewCopy(id,store:store,strict:true)
        XCTAssertEqual(mismatch.states[target.path],"SHA-256 校验失败")
        XCTAssertTrue(mismatch.eligible.isEmpty)
        let other = try dir("other")
        let second = try await interrupt(other)
        let review = try engine.reviewCopy(second,store:store,strict:false)
        let cp = review.events[other.appendingPathComponent("input/movie").path]!.partial!
        let partial = other.appendingPathComponent("input/"+cp.name)
        let corrupt = try FileHandle(forWritingTo:partial)
        try corrupt.write(contentsOf:Data([5]))
        try corrupt.close()
        let blocked = try engine.copy(review.selection(review.eligible),store:store)
        XCTAssertEqual(blocked.failed,1)
        XCTAssertTrue(fact(other.appendingPathComponent("input/movie")) == nil)
        XCTAssertTrue(fact(partial) != nil)
        try Data("new".utf8).write(to:file)
        XCTAssertTrue(try engine.reviewCopy(second,store:store,strict:false).eligible.isEmpty)
        var attempts = 0
        let success = try withCopyRetry(limit:2,gate:CopyGate(),retry:{_ in}) {
            attempts += 1
            if attempts == 1 {throw CopyIOError("timeout",code:ETIMEDOUT)}
            return attempts
        }
        XCTAssertEqual(success,2)
        XCTAssertThrowsError(try withCopyRetry(limit:2,gate:CopyGate(),retry:{_ in fatalError()}) {
            throw CopyIOError("permission",code:EACCES)
        })
        XCTAssertEqual(try store.list().count,2)
        try store.forget(id)
        XCTAssertTrue(fact(target) != nil)
        XCTAssertEqual(try store.list().count,1)
        print("PASS SQLite reopen, 8 MiB checkpoint, tail-only recovery, SHA-256, missing repair, changed source, damaged partial, retry classification")
    }
}

extension EngineTests {
    func testExclusiveUpload() throws {
        XCTAssertTrue(Engine.canPublishExclusively(ENOTSUP,network:true))
        for code in [EEXIST,EACCES,EIO,ENOSPC,EPERM] {
            XCTAssertTrue(!Engine.canPublishExclusively(code,network:true))
        }
        XCTAssertTrue(!Engine.canPublishExclusively(ENOTSUP,network:false))
        let target = try dir("share"), source = try file("source")
        let input = open(source.path,O_RDONLY), parent = open(target.path,O_RDONLY|O_DIRECTORY)
        defer {close(input);close(parent)}
        var info = stat()
        XCTAssertEqual(fstat(input,&info),0)
        let stamp = CopyStamp(info), gate = CopyGate()
        let expected = try digest(input,stamp.bytes,gate)
        func send(_ name:String, hash:Data? = nil, validate:() throws -> Void = {}) throws -> CopyStamp {
            try engine.publishExclusive(input,to:parent,name:name,source:input,stamp:stamp,
                attributes:true,expected:hash ?? expected,gate:gate,validate:validate)
        }
        let done = try send("ok")
        XCTAssertEqual(try engine.checkedHash(target.appendingPathComponent("ok"),stamp:done,gate:gate),expected)
        XCTAssertThrowsError(try send("ok"))
        let race = target.appendingPathComponent("race")
        let other = Data("another writer".utf8)
        XCTAssertThrowsError(try send("race") {try other.write(to:race,options:.withoutOverwriting)})
        XCTAssertEqual(try Data(contentsOf:race),other)
        let link = target.appendingPathComponent("link")
        try fm.createSymbolicLink(at:link,withDestinationURL:race)
        XCTAssertThrowsError(try send("link"))
        XCTAssertEqual(try Data(contentsOf:race),other)
        XCTAssertThrowsError(try send("bad",hash:Data()))
        XCTAssertTrue(!fm.fileExists(atPath:target.appendingPathComponent("bad").path))
        var calls = 0
        XCTAssertThrowsError(try send("cancel") {
            calls += 1
            if calls == 2 {throw CancellationError()}
        })
        XCTAssertEqual(calls,2)
        XCTAssertTrue(!fm.fileExists(atPath:target.appendingPathComponent("cancel").path))
        let swapped = target.appendingPathComponent("swapped")
        XCTAssertThrowsError(try send("swapped") {
            if self.fm.fileExists(atPath:swapped.path) {
                try self.fm.moveItem(at:swapped,to:target.appendingPathComponent("moved"))
                try other.write(to:swapped,options:.withoutOverwriting)
            }
        })
        XCTAssertEqual(try Data(contentsOf:swapped),other)
        print("PASS exclusive upload, collision, symlink, cancellation, corruption and concurrent replacement")
    }

    func testIncremental() throws {
        let dst = try dir("out"), src = try file("-资料 : a")
        let target = dst.appendingPathComponent(src.lastPathComponent)
        let store = try TransferStore(root.appendingPathComponent("db.sqlite"))
        func plan(_ strict:Bool = false, history:TransferStore? = nil) throws -> CopyPlan {
            try engine.planCopy([Source(url:src)],to:dst,mode:.physical,
                options:CopyOptions(incremental:true,strict:strict),history:history)
        }
        var first = try plan()
        XCTAssertEqual(first.items.first?.status,"新增文件")
        first.persist = true
        first.verify = true
        XCTAssertEqual(try engine.copy(first,store:store).finished,1)
        XCTAssertEqual(try plan(true).items.first?.status,"内容相同")
        let original = try Data(contentsOf:src)
        let changed = Data(repeating:65,count:original.count)
        try changed.write(to:src)
        let date = Date(timeIntervalSince1970:1700000000)
        for url in [src,target] {try fm.setAttributes([.modificationDate:date],ofItemAtPath:url.path)}
        XCTAssertEqual(try plan().items.first?.status,"疑似相同")
        XCTAssertEqual(try plan(true,history:store).items.first?.status,"仅来源更改")
        let sibling = root.appendingPathComponent("sibling")
        try fm.linkItem(at:target,to:sibling)
        var update = try plan(true)
        XCTAssertEqual(update.items.first?.status,"同属性内容不同")
        XCTAssertTrue(!update.ready)
        update.selectReplacements([target.path])
        XCTAssertTrue(update.ready && !update.fits(0))
        update.selectReplacements([])
        XCTAssertEqual(update.writes,0)
        update.selectReplacements([target.path])
        update.persist = true
        let archive = try TransferStore(root.appendingPathComponent("replacements.sqlite"))
        let result = try engine.copy(update,store:archive)
        XCTAssertEqual(try archive.events(update.id)[target.path]?.backup,result.backups.first)
        XCTAssertEqual(try archive.plan(update.id).replacements.count,1)
        XCTAssertEqual(result.verified,1)
        XCTAssertEqual(result.backups.count,1)
        XCTAssertEqual(try Data(contentsOf:URL(fileURLWithPath:result.backups[0])),original)
        XCTAssertEqual(try Data(contentsOf:sibling),original)
        XCTAssertEqual(try Data(contentsOf:target),changed)
        try Data("third".utf8).write(to:target)
        XCTAssertEqual(try plan(true,history:store).items.first?.status,"双方已更改")
        try original.write(to:src)
        var race = try plan(true,history:store)
        XCTAssertEqual(race.items.first?.status,"仅目标更改")
        race.selectReplacements([target.path])
        try Data("concurrent writer".utf8).write(to:target)
        XCTAssertEqual(try engine.copy(race).failed,1)
        XCTAssertEqual(try Data(contentsOf:target),Data("concurrent writer".utf8))
        var disguised = try plan()
        disguised.selectReplacements([target.path])
        let before = try fm.attributesOfItem(atPath:target.path)[.modificationDate]!
        let latest = Data(repeating:98,count:"concurrent writer".utf8.count)
        try latest.write(to:target)
        try fm.setAttributes([.modificationDate:before],ofItemAtPath:target.path)
        XCTAssertEqual(try engine.copy(disguised).failed,1)
        XCTAssertEqual(try Data(contentsOf:target),latest)
        // Force publication to fail after the original has been moved aside.
        let fd = try engine.directory(dst,dev:first.root.dev)
        defer {close(fd)}
        let conflict = try plan(true).items[0].conflict!
        XCTAssertThrowsError(try engine.publishReplacement(conflict,to:fd,path:dst,name:target.lastPathComponent,
                                                         temp:"missing-stage",gate:CopyGate(),validate:{}))
        XCTAssertEqual(try Data(contentsOf:target),latest)
        try fm.moveItem(at:target,to:root.appendingPathComponent("previous"))
        try changed.write(to:src)
        try fm.setAttributes([.modificationDate:date],ofItemAtPath:src.path)
        let recovered = try engine.reviewCopy(update.id,store:archive,strict:false)
        XCTAssertTrue(recovered.eligible.contains(target.path))
        XCTAssertTrue(try recovered.selection([target.path]).replacements.isEmpty)
        try fm.linkItem(at:src,to:target)
        let same = try plan(true)
        XCTAssertTrue(same.items[0].conflict == nil && !same.ready)
        print("PASS incremental classification, history, hard links, concurrent changes and rollback")
        let smb = StorageCheck(root:dst,identity:first.root,uuid:nil,format:"smbfs",local:nil,internalDisk:nil,readOnly:false,hardLinks:false,writable:true)
        XCTAssertTrue(CopyPolicy.network(smb))
        XCTAssertEqual(CopyPolicy.method(.smart,clone:true,size:8388608,network:true,rsync:false),.stream)
        XCTAssertEqual(CopyPolicy.method(.clone,clone:true,size:1,network:true,rsync:false),nil)
        try original.write(to:src)
        let out = try dir("rsync out")
        XCTAssertThrowsError(try engine.planCopy([Source(url:src)],to:out,mode:.smart,options:CopyOptions(rsyncPath:"/missing/rsync")))
        if RsyncTool.available.contains("/usr/bin/rsync") {
            let options = CopyOptions(incremental:true,rsyncPath:"/usr/bin/rsync")
            XCTAssertThrowsError(try engine.planCopy([Source(url:src)],to:out,mode:.physical,options:options))
            do { _ = try RsyncTool.probe("/usr/bin/rsync") }
            catch where error.localizedDescription == "rsync 版本不支持" {
                print("SKIP legacy rsync")
                return
            }
            let p = try engine.planCopy([Source(url:src)],to:out,mode:.smart,options:options)
            XCTAssertEqual(p.items.first?.method,.rsync)
            let copied = try engine.copy(p)
            XCTAssertEqual(copied.notes,[])
            XCTAssertEqual(copied.verified,1)
            XCTAssertEqual(try Data(contentsOf:out.appendingPathComponent(src.lastPathComponent)),original)
            print("rsync OK",p.rsync!.version)
        }
    }
}

extension EngineTests {
    func testRecoveryFaults() throws {
        let src = try dir("src"), dst = try dir("dst")
        let source = try file("src/one"), target = try file("dst/one")
        let original = try Data(contentsOf:target)
        let db = root.appendingPathComponent("history.sqlite")
        let store = try TransferStore(db)
        var conn:OpaquePointer?
        XCTAssertEqual(sqlite3_open(db.path,&conn),SQLITE_OK)
        defer {sqlite3_close(conn)}
        func sql(_ text:String) {XCTAssertEqual(sqlite3_exec(conn,text,nil,nil,nil),SQLITE_OK)}
        func replace() throws -> CopyPlan {
            var p = try engine.planCopy([Source(url:source)],to:dst,mode:.physical)
            p.selectReplacements([target.path])
            p.persist = true
            return p
        }
        sql("CREATE TRIGGER deny BEFORE INSERT ON events BEGIN SELECT RAISE(FAIL,'test'); END")
        XCTAssertTrue(try engine.copy(replace(),store:store).failed > 0)
        XCTAssertEqual(try Data(contentsOf:target),original)
        XCTAssertEqual(try fm.contentsOfDirectory(atPath:dst.path),["one"])
        sql("DROP TRIGGER deny")
        sql("CREATE TRIGGER denyFinal BEFORE INSERT ON events WHEN EXISTS(SELECT 1 FROM events WHERE id=NEW.id AND path=NEW.path) BEGIN SELECT RAISE(FAIL,'test'); END")
        let p = try replace()
        let result = try engine.copy(p,store:store)
        XCTAssertTrue(result.failed > 0 && result.backupTargets == [target.path])
        let review = try engine.reviewCopy(p.id,store:TransferStore(db),strict:true)
        XCTAssertEqual(review.events[target.path]?.backup,result.backups.first)
        XCTAssertEqual(try Data(contentsOf:URL(fileURLWithPath:result.backups[0])),original)
        XCTAssertEqual(try Data(contentsOf:target),try Data(contentsOf:source))
        try fm.moveItem(at:target,to:root.appendingPathComponent("published"))
        let interrupted = try engine.reviewCopy(p.id,store:TransferStore(db),strict:false)
        XCTAssertTrue(interrupted.eligible.isEmpty && interrupted.events[target.path]?.backup != nil)
        sql("DROP TRIGGER denyFinal")
        sql("INSERT INTO transfers VALUES('bad',x'01',x'01')")
        let listing = try store.listing()
        XCTAssertEqual(listing.damaged,1)
        XCTAssertEqual(listing.records.count,2)
        _ = try file("src/two")
        var both = try engine.planCopy([Source(url:src)],to:dst,mode:.physical)
        both.persist = true
        _ = try engine.copy(both,store:store)
        try fm.moveItem(at:dst.appendingPathComponent("src"),to:root.appendingPathComponent("saved"))
        let preview = try engine.reviewCopy(both.id,store:store,strict:false)
        let part = try engine.copy(preview.selection([dst.appendingPathComponent("src/one").path]),store:store)
        XCTAssertEqual(part.remaining,1)
        XCTAssertEqual(try store.list().first?.status,"部分补传")
        print("PASS replacement journal faults, missing publication, damaged summary and partial recovery")
    }
}

extension EngineTests {
    func testStageCancellation() async throws {
        let executable = URL(fileURLWithPath:CommandLine.arguments[0]).standardizedFileURL
        var s = stat()
        XCTAssertEqual(lstat(executable.path,&s),0)
        let tool = RsyncTool(path:executable.path,stamp:CopyStamp(s),version:"test")
        for kind in ["clean","foreign"] {
            let parent = try dir(kind)
            let input = parent.appendingPathComponent("stage-fixture")
            try Data(kind.utf8).write(to:input)
            let fd = open(parent.path,O_DIRECTORY|O_RDONLY)
            defer {close(fd)}
            let worker = Task.detached {
                try tool.stage(source:input,parent:parent,directory:fd,gate:CopyGate())
            }
            var observed = false
            for _ in 0..<500 {
                if try fm.subpathsOfDirectory(atPath:parent.path).contains(where:{$0.hasSuffix("/payload")}) {
                    observed = true
                    worker.cancel()
                    break
                }
                try await Task.sleep(nanoseconds:5_000_000)
            }
            XCTAssertTrue(observed)
            do {_ = try await worker.value; preconditionFailure("unexpected handoff")}
            catch is CancellationError {XCTAssertEqual(kind,"clean")}
            catch {
                XCTAssertEqual(kind,"foreign")
                XCTAssertTrue(error.localizedDescription.contains(parent.path+"/.duolinnk-rsync-"))
            }
            let entries = try fm.subpathsOfDirectory(atPath:parent.path)
            XCTAssertTrue(!entries.contains(where:{$0.hasSuffix("/payload")}))
            if kind == "clean" {XCTAssertEqual(entries,["stage-fixture"])}
            else {XCTAssertTrue(entries.contains(where:{$0.hasSuffix("/other")}))}
        }
        print("PASS cancellation before rsync handoff, foreign entry preserved and reported")
    }
}

extension EngineTests {
    func testLinkConversion() throws {
        let src = try dir("input"), dst = try dir("output")
        let source = src.appendingPathComponent("电影.mkv")
        let target = dst.appendingPathComponent("电影.mkv")
        let content = Data("new".utf8)
        try content.write(to:source)
        try content.write(to:target)
        let old = fact(target)!.key
        let plan = try engine.plan([Source(url:source)],dst)
        let entry = plan.entries[0]
        XCTAssertEqual(entry.logicalBytes,3)
        XCTAssertEqual(entry.result,"同名冲突")
        let match = try engine.compareLink(entry,root:plan.destKey)
        XCTAssertTrue(match.equal)
        let control = LinkControl(approved:[target.path:match])
        _ = try engine.execute(plan)
        XCTAssertEqual(fact(target)?.key,old)
        let blocked = try engine.execute(plan,control:control) { snapshot in
            if snapshot.entries.first?.linkBackup != nil {throw Failure("no journal")}
        }
        XCTAssertEqual(blocked.status,"部分完成")
        XCTAssertEqual(fact(target)?.key,old)
        XCTAssertEqual(try fm.contentsOfDirectory(atPath:dst.path),["电影.mkv"])
        try Data("bad".utf8).write(to:target)
        let stale = try engine.execute(plan,control:control)
        XCTAssertEqual(stale.status,"部分完成")
        XCTAssertEqual(try Data(contentsOf:target),Data("bad".utf8))
        XCTAssertTrue(try !engine.compareLink(entry,root:plan.destKey).equal)
        try content.write(to:target)
        let approval = try engine.compareLink(entry,root:plan.destKey)
        let history = Store(file:root.appendingPathComponent("test.sqlite"))
        var beforeMove = false
        let result = try engine.execute(plan,control:LinkControl(approved:[target.path:approval])) { snapshot in
            try history.save(snapshot)
            if snapshot.entries[0].linkBackup != nil && fact(target)?.key == approval.conflict.target.key {beforeMove = true}
        }
        XCTAssertTrue(beforeMove)
        XCTAssertEqual(result.status,"成功")
        XCTAssertEqual(fact(target)?.key,fact(source)?.key)
        let backup = URL(fileURLWithPath:try history.load()[0].entries[0].linkBackup!)
        XCTAssertEqual(fact(backup)?.key,approval.conflict.target.key)
        XCTAssertEqual(try Data(contentsOf:backup),content)
        XCTAssertEqual(try engine.verify(result).entries[0].check,"仍关联")
        var conn:OpaquePointer?
        XCTAssertEqual(sqlite3_open(history.file.path,&conn),SQLITE_OK)
        defer {sqlite3_close(conn)}
        XCTAssertEqual(sqlite3_exec(conn,"INSERT INTO jobs VALUES('malformed',x'01')",nil,nil,nil),SQLITE_OK)
        var damaged = 0
        XCTAssertEqual(try history.load {damaged += 1}.count,1)
        XCTAssertEqual(damaged,1)
        let restored = try Archive.read(Archive(jobs:[result]).encode(),excluding:[])
        XCTAssertEqual(restored.first?.entries.first?.linkBackup,backup.path)
        var bad = result
        bad.entries[0].linkBackup = source.path
        XCTAssertThrowsError(try Archive.read(Archive(jobs:[bad]).encode(),excluding:[]))
        print("PASS damaged link history isolated, validated backup path on import")
        print("PASS hard link conversion: opt-in, stale approval, failed journal, retained original and history")
    }
}

extension EngineTests {
    func testPausedLinkCancellation() async throws {
        let dst = try dir("target")
        let source = try file("source")
        let p = try engine.plan([Source(url:source)],dst)
        let gate = CopyGate()
        gate.setPaused(true)
        let (ready,signal) = AsyncStream<Void>.makeStream()
        let worker = Task.detached {
            defer {signal.finish()}
            return try Engine().execute(p,control:LinkControl(gate:gate)) {_ in signal.yield(())}
        }
        for await _ in ready {break}
        XCTAssertTrue(fact(p.entries[0].dst) == nil)
        worker.cancel()
        let result = try await worker.value
        XCTAssertEqual(result.status,"已取消")
        XCTAssertTrue(fact(p.entries[0].dst) == nil)
        let fresh = CopyGate()
        fresh.setPaused(true)
        let resume = Task.detached {try Engine().execute(p,control:LinkControl(gate:fresh))}
        fresh.setPaused(false)
        XCTAssertEqual(try await resume.value.status,"成功")
        XCTAssertEqual(fact(p.entries[0].dst)?.key,fact(source)?.key)
        print("PASS paused link cancellation, resume and file identity")
    }
}

extension EngineTests {
    func testLinkRecovery() throws {
        let dst = try dir("out")
        let src = try file("episode")
        let target = dst.appendingPathComponent("episode")
        try fm.copyItem(at:src,to:target)
        var job = try engine.plan([Source(url:src)],dst)
        job.status = "中断"
        let store = Store(file:root.appendingPathComponent("link.sqlite"))
        try store.save(job)
        let match = try engine.compareLink(job.entries[0],root:job.destKey)
        let backup = dst.appendingPathComponent("DuoLinnk-"+UUID().uuidString+".backup")
        job.entries[0].linkBackup = backup.path
        job.entries[0].conversion = ConversionIntent(parent:job.destKey,original:match.conflict.target,
            digest:match.conflict.targetHash!,stage:".duolinnk-link-"+UUID().uuidString)
        job.checkpoint = 0..<1
        try store.save(job)
        let interrupted = try store.load()[0]
        let row = interrupted.entries[0]
        XCTAssertTrue(engine.conversionState(row,job:interrupted) == .untouched)
        try fm.moveItem(at:target,to:backup)
        XCTAssertTrue(engine.conversionState(row,job:interrupted) == .missing)
        XCTAssertThrowsError(try engine.continuationPlan(interrupted))
        let exported = try Archive(jobs:[interrupted]).encode()
        XCTAssertTrue(!String(decoding:exported,as:UTF8.self).contains("duolinnk-link-"))
        let imported = try Archive.read(exported,excluding:[])[0]
        XCTAssertThrowsError(try engine.restoreOriginal(imported.entries[0],job:imported))
        let occupied = try file("out/episode")
        XCTAssertThrowsError(try engine.restoreOriginal(row,job:interrupted))
        try fm.moveItem(at:occupied,to:root.appendingPathComponent("foreign"))
        try engine.restoreOriginal(row,job:interrupted)
        XCTAssertThrowsError(try engine.restoreOriginal(row,job:interrupted))
        let resumed = try engine.continuationPlan(interrupted)
        XCTAssertTrue(resumed.id != job.id && resumed.entries[0].result == "同名冲突")
        XCTAssertEqual(fact(target)?.key,match.conflict.target.key)
        try fm.moveItem(at:src,to:root.appendingPathComponent("previous"))
        _ = try file("episode")
        XCTAssertThrowsError(try engine.continuationPlan(interrupted))
        var conn:OpaquePointer?
        XCTAssertEqual(sqlite3_open(store.file.path,&conn),SQLITE_OK)
        defer { sqlite3_close(conn) }
        XCTAssertEqual(sqlite3_exec(conn,"UPDATE link_delta SET data=x'ff'",nil,nil,nil),SQLITE_OK)
        var damaged = 0
        XCTAssertTrue(try store.load{ damaged += 1 }.isEmpty)
        XCTAssertEqual(damaged,1)
        try store.save(interrupted)
        XCTAssertEqual(try store.load().count,1)
        print("PASS delta replay, damaged checkpoint isolation, restore, import restrictions and source replacement")
    }
}

extension EngineTests {
    func testResolvedConversion() throws {
        let dst = try dir("output")
        let src = try file("film"), other = try file("episode")
        let target = dst.appendingPathComponent("film")
        try fm.copyItem(at:src,to:target)
        var old = try engine.plan([Source(url:src),Source(url:other)],dst)
        old.status = "中断"
        let match = try engine.compareLink(old.entries[0],root:old.destKey)
        let backup = dst.appendingPathComponent("DuoLinnk-"+UUID().uuidString+".backup")
        let stage = dst.appendingPathComponent(".duolinnk-link-"+UUID().uuidString)
        try fm.linkItem(at:src,to:stage)
        try fm.moveItem(at:target,to:backup)
        old.entries[0].linkBackup = backup.path
        old.entries[0].conversion = ConversionIntent(parent:old.destKey,original:match.conflict.target,
            digest:match.conflict.targetHash!,stage:stage.lastPathComponent)
        let row = old.entries[0]
        let parked = root.appendingPathComponent("parked")
        let move:(URL)throws->Void = {url in try self.fm.moveItem(at:url,to:parked)}
        XCTAssertThrowsError(try engine.recycleTemporary(row,job:old,expected:stage,history:[],move:move))
        try engine.restoreOriginal(row,job:old)
        let store = Store(file:root.appendingPathComponent("history.sqlite"))
        try store.save(old.recordingRestore(row))
        let restored = try store.load()[0]
        XCTAssertTrue(restored.pendingConversions.isEmpty && restored.conversionRecords.count == 1)
        XCTAssertTrue(engine.conversionState(restored.entries[0],job:restored) == .restored)
        XCTAssertThrowsError(try engine.restoreOriginal(restored.entries[0],job:restored))
        let fresh = try engine.plan([Source(url:src)],dst)
        let approval = try engine.compareLink(fresh.entries[0],root:fresh.destKey)
        let later = try engine.execute(fresh,control:LinkControl(approved:[target.path:approval]))
        XCTAssertEqual(later.status,"成功")
        let plan = try engine.continuationPlan(restored)
        XCTAssertEqual(plan.entries.map(\.result),["已关联","待创建"])
        let legacy = try engine.verify(old)
        XCTAssertThrowsError(try engine.continuationPlan(legacy))
        XCTAssertEqual(try engine.continuationPlan(legacy,history:[later]).entries.map(\.result),["已关联","待创建"])
        let newer = URL(fileURLWithPath:later.entries[0].linkBackup!)
        try fm.moveItem(at:newer,to:root.appendingPathComponent("original"))
        try fm.copyItem(at:src,to:newer)
        XCTAssertThrowsError(try engine.continuationPlan(legacy,history:[later]))
        XCTAssertThrowsError(try engine.recycleTemporary(row,job:old,expected:target,history:[],move:move))
        try engine.recycleTemporary(restored.entries[0],job:restored,expected:stage,history:[],move:move)
        XCTAssertEqual(fact(parked)?.key,fact(src)?.key)
        try fm.copyItem(at:other,to:stage)
        XCTAssertTrue(engine.temporaryLink(row,job:old) == nil)
        XCTAssertThrowsError(try engine.recycleTemporary(restored.entries[0],job:restored,expected:stage,history:[],move:move))
        let result = try engine.execute(plan)
        XCTAssertEqual(result.status,"成功")
        XCTAssertEqual(fact(dst.appendingPathComponent("episode"))?.key,fact(other)?.key)
        print("PASS restored journal reload, Build 20 proof, swapped backup, staged link identity and mixed resume")
    }
}
