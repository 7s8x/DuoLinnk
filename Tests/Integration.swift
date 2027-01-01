import SwiftUI

@main struct IntegrationChecks {
    @MainActor static func main() async throws {
        let app = NSApplication.shared
        let m = Model(load:false)
        precondition(m.page == 1 && m.prefs.start == workspaceOrder.first)
        precondition(workspaceOrder.map { tabs[$0] } == ["硬链接","复制","查询","历史"])
        let bridge = SystemBridge()
        bridge.model = m
        bridge.applicationDidFinishLaunching(Notification(name:NSApplication.didFinishLaunchingNotification))
        precondition((app.servicesProvider as? SystemBridge) === bridge)
        let url = URL(fileURLWithPath:CommandLine.arguments[1],isDirectory:true)
        let queueDB = url.appendingPathComponent("queue.sqlite")
        let queueModel = Model(load:false,transferFile:queueDB)
        queueModel.prefs.record = true
        let output = url.appendingPathComponent("queue")
        try FileManager.default.createDirectory(at:output,withIntermediateDirectories:false)
        for i in 1...3 {
            let src = url.appendingPathComponent("input-\(i)")
            try Data("sample".utf8).write(to:src)
            if i == 3 {queueModel.prefs.record = false}
            queueModel.copies.preview = try Engine().planCopy([Source(url:src)],to:output,mode:.physical)
            queueModel.enqueueCopy()
        }
        queueModel.prefs.record = true
        precondition(queueModel.copies.queue.count == 2 && queueModel.copies.queue.allSatisfy{!$0.persist && !$0.resume})
        while let worker = queueModel.copyTask {await worker.value}
        let rows = try TransferStore(queueDB).list()
        precondition(rows.count == 1 && rows[0].title.contains("input-1") && queueModel.copies.completed.count == 3)
        print("PASS pending copies stay private after re-enabling history")
        let dst = url.appendingPathComponent("目标",isDirectory:true)
        let a = url.appendingPathComponent("第一集.txt"), b = url.appendingPathComponent("第二集.txt")
        try FileManager.default.createDirectory(at:dst,withIntermediateDirectories:false)
        try Data("one".utf8).write(to:a,options:.withoutOverwriting)
        try Data("two".utf8).write(to:b,options:.withoutOverwriting)
        let links = Model(load:false)
        let out = url.appendingPathComponent("link-output")
        try FileManager.default.createDirectory(at:out,withIntermediateDirectories:false)
        links.pauseLinks(true,all:true)
        let firstLink = url.appendingPathComponent("队列第一集.txt")
        let secondLink = url.appendingPathComponent("队列第二集.txt")
        for source in [firstLink,secondLink] {
            try Data("link".utf8).write(to:source,options:.withoutOverwriting)
            links.sources = [Source(url:source)]
            links.dest = out
            links.preview()
            await links.task?.value
            links.enqueueLinks()
        }
        precondition(links.links.active == nil && links.links.queue.count == 2)
        links.prefs.record = false
        links.prefs.record = true
        precondition(links.links.queue.allSatisfy{!$0.record})
        links.pauseLinks(false,all:true)
        while let worker = links.linkTask {await worker.value}
        precondition(links.links.results.count == 2 && links.persisted.isEmpty)
        precondition(links.links.results.allSatisfy{$0.counts.made == 1 && $0.status == "成功"})
        precondition(fact(out.appendingPathComponent(firstLink.lastPathComponent))?.key == fact(firstLink)?.key)
        links.showCopies = true
        links.openLinkHistory()
        precondition(!links.showCopies && links.page == 2 && links.selected == links.jobs.first?.id)
        let existing = try Engine().plan([Source(url:firstLink)],out)
        links.prefs.record = false
        let unfinished = url.appendingPathComponent("pending-link")
        try Data("pending".utf8).write(to:unfinished,options:.withoutOverwriting)
        var stopped = try Engine().plan([Source(url:firstLink),Source(url:unfinished)],out,skipHidden:true)
        stopped.status = "中断"
        links.continueLinks(stopped)
        await links.task?.value
        precondition(links.page == 1 && links.plan?.id != stopped.id && links.plan?.entries.first?.result == "已关联")
        precondition(links.conversions.isEmpty && links.links.count == 0)
        let pendingLink = out.appendingPathComponent(unfinished.lastPathComponent)
        precondition(links.linkHidden == true && fact(pendingLink) == nil)
        links.enqueueLinks()
        await links.linkTask?.value
        precondition(fact(pendingLink)?.key == fact(unfinished)?.key && links.persisted.isEmpty)
        precondition(links.links.results.first?.counts.made == 1 && links.links.results.first?.counts.skipped == 1)
        print("PASS interruption opens a fresh draft, then skips existing and creates only pending links")
        let filter = LinkFilter(index:2,term:"第一",collapsed:[],approved:[])
        precondition(filter.match(existing).0 == [0])
        let clash = url.appendingPathComponent("clash")
        let occupied = out.appendingPathComponent("clash")
        for f in [clash,occupied] {try Data("identical".utf8).write(to:f)}
        links.prefs.record = false
        links.sources = [Source(url:clash)]
        links.dest = out
        links.linkStrict = true
        links.preview()
        await links.task?.value
        let reviewed = links.plan!
        links.enqueueLinks()
        precondition(links.linkTask == nil && links.plan != nil)
        links.conversions[occupied.path] = try Engine().compareLink(reviewed.entries[0],root:reviewed.destKey)
        links.enqueueLinks(confirmed:UUID())
        precondition(links.linkTask == nil)
        links.preview()
        await links.task?.value
        precondition(links.conversions.isEmpty)
        let currentPlan = links.plan!
        links.conversions[occupied.path] = try Engine().compareLink(currentPlan.entries[0],root:currentPlan.destKey)
        links.enqueueLinks(confirmed:currentPlan.id)
        await links.linkTask?.value
        precondition(fact(occupied)?.key == fact(clash)?.key && links.links.results.first?.backups.count == 1)
        print("PASS hard link drafts, queue pause, serial execution, privacy, filtering and history")
        let spec = try PropertyListSerialization.propertyList(from:Data(contentsOf:URL(fileURLWithPath:"Info.plist")),format:nil) as! [String:Any]
        let services = spec["NSServices"] as! [[String:Any]]
        precondition(services.count == FinderAction.allCases.count)
        for service in services {
            let message = service["NSMessage"] as! String
            precondition(bridge.responds(to:NSSelectorFromString(message+":userData:error:")))
        }
        @MainActor func receive(_ action:FinderAction,_ items:[URL]) -> NSString? {
            let service = services.first {($0["NSUserData"] as? String) == action.rawValue}!
            let board = NSPasteboard.withUniqueName()
            defer {board.releaseGlobally()}
            precondition(board.writeObjects(items as [NSURL]))
            var error:NSString?
            bridge.duoLinkSelection(board,userData:service["NSUserData"] as? String,error:&error)
            return error
        }
        precondition(receive(.compare,[a,b]) == nil)
        precondition(m.compare && m.pair.compactMap{$0?.path} == [a.path,b.path])
        precondition(receive(.compare,[a]) != nil)
        precondition(receive(.destination,[b]) != nil && m.dest == nil)
        precondition(receive(.source,[a,b]) == nil && m.page == 1 && m.sources.count == 2)
        precondition(receive(.destination,[dst]) == nil)
        await m.task?.value
        precondition(m.plan?.files.count == 2)
        precondition(receive(.query,[a,b]) == nil)
        await m.task?.value
        precondition(m.report.stats.total == 2 && m.page == 0)
        bridge.application(app,open:[a,b,a])
        await m.pendingOpen?.value
        await m.task?.value
        precondition(m.inputs.count == 2 && m.report.stats.total == 2)
        let files = try FileManager.default.contentsOfDirectory(atPath:dst.path)
        precondition(files.isEmpty && fact(a)?.count == 1 && fact(b)?.count == 1)
        precondition(bridge.applicationDockMenu(app)?.items.count == 4)
        precondition(bridge.applicationShouldTerminate(app) == .terminateNow)
        precondition(bridge.applicationDockMenu(app)?.items.map(\.tag) == [1,3,0,2])
        precondition(m.copies.automatic && m.copies.options.incremental)
        m.copies.destination = dst
        m.copies.mode = .physical
        m.addCopies([Source(url:a)])
        await m.copyScan?.value
        precondition(m.page == 3 && m.copies.preview?.count == 1 && m.sources.count == 2)
        m.enqueueCopy()
        precondition(m.copies.automatic && m.copies.active?.mode == .physical)
        let first = m.copyTask
        m.copies.preview = try Engine().planCopy([Source(url:b)],to:dst,mode:.physical)
        m.enqueueCopy()
        precondition(m.copies.count == 2 && m.copies.showingTransfers)
        await first?.value
        await m.copyTask?.value
        precondition(m.copies.completed.count == 2 && m.copies.completed.allSatisfy{$0.progress.finished == 1})
        precondition(m.copies.count == 0 && m.jobs.isEmpty)
        precondition(fact(a)?.key != fact(dst.appendingPathComponent(a.lastPathComponent))?.key)
        print("PASS independent drafts, Dock ordering, two serial copies and session results")
        let database = url.appendingPathComponent("copy-test.sqlite")
        let recorded = Model(load:false,transferFile:database)
        let recDest = url.appendingPathComponent("history")
        try FileManager.default.createDirectory(at:recDest,withIntermediateDirectories:false)
        recorded.copies.verify = true
        recorded.copies.preview = try Engine().planCopy([Source(url:a)],to:recDest,mode:.smart)
        recorded.enqueueCopy()
        await recorded.copyTask?.value
        let launched = Model(load:false,transferFile:database)
        launched.refreshCopyHistory()
        precondition(launched.copyRecords.count == 1 && launched.copyRecords[0].verified == 1)
        let id = launched.copyRecords[0].id
        let saved = recDest.appendingPathComponent(a.lastPathComponent)
        try FileManager.default.moveItem(at:saved,to:url.appendingPathComponent("moved"))
        launched.inspectCopy(id,strict:false)
        await launched.task?.value
        precondition(launched.copyReview?.eligible == [saved.path])
        launched.repairCopy([saved.path])
        await launched.copyTask?.value
        precondition(launched.copyRecords.count == 1 && launched.copyRecords[0].status == "补传完成")
        launched.inspectCopy(id,strict:true)
        await launched.task?.value
        precondition(launched.copyReview?.states[saved.path] == "校验通过")
        precondition(launched.copyRecords.first?.checkedCount == 1 && launched.copyRecords.first?.checkedIssues == 0)
        launched.prefs.record = false
        launched.copies.preview = try Engine().planCopy([Source(url:b)],to:recDest,mode:.physical)
        launched.enqueueCopy()
        await launched.copyTask?.value
        launched.refreshCopyHistory()
        precondition(launched.copyRecords.count == 1 && launched.copies.completed.first?.progress.finished == 1)
        print("PASS copy history reload, selective recovery, strict verification and session-only privacy")
        try Data("older".utf8).write(to:saved)
        launched.copies.options = CopyOptions(incremental:true,strict:true)
        launched.copies.destination = recDest
        launched.addCopies([Source(url:a)])
        await launched.copyScan?.value
        launched.copies.preview?.selectReplacements([saved.path])
        let revision = launched.copies.preview!.id
        launched.enqueueCopy()
        precondition(launched.copies.count == 0)
        launched.copies.preview?.selectReplacements([])
        launched.copies.preview?.selectReplacements([saved.path])
        launched.enqueueCopy(confirmed:revision)
        precondition(launched.copies.count == 0)
        launched.enqueueCopy(confirmed:launched.copies.preview!.id)
        await launched.copyTask?.value
        precondition(launched.copies.completed.first?.progress.backups.count == 1)
        print("PASS replacement confirmation scoped to current selection")
        m.busy = "test"
        precondition(receive(.destination,[dst]) != nil)
        precondition(m.prefs.notify != true)
        print("PASS Finder selectors and private pasteboards, 4 actions, preflight only, invalid/busy selection, multi-open, Dock menu and idle quit")
    }
}
