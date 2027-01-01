import SwiftUI
@main struct Preview {
    @MainActor static func main() throws {
        let app = NSApplication.shared
        app.applicationIconImage = NSImage(contentsOfFile:"Artwork/DuoLinnk.icns")
        let model = Model(load:false)
        let root = URL(fileURLWithPath:CommandLine.arguments[1])
        let fm = FileManager.default
        let src = root.appendingPathComponent("纪录片")
        let dst = root.appendingPathComponent("媒体库")
        for u in [src,dst] {try fm.createDirectory(at:u,withIntermediateDirectories:true)}
        for i in 1...10 { try Data("demo".utf8).write(to:src.appendingPathComponent("山海纪行 · 第\(i)集.mkv"),options:.withoutOverwriting) }
        let e = Engine()
        model.sources = [Source(url:src)]; model.dest = dst
        model.plan = try e.plan(model.sources,dst)
        let job = try e.execute(model.plan!)
        try fm.moveItem(at:job.files[0].dst,to:root.appendingPathComponent("backup"))
        try Data("next".utf8).write(to:src.appendingPathComponent("新增节目.mkv"),options:.withoutOverwriting)
        try Data("extra".utf8).write(to:dst.appendingPathComponent("纪录片/额外花絮.mkv"),options:.withoutOverwriting)
        model.jobs = [try e.verify(job)]; model.selected = job.id
        model.inputs = [src]; model.report = e.report([src],deep:true,scopes:[dst])
        model.results = QueryRows(model.report.hits); model.selection = [model.report.hits.first!.id]
        for n in 0..<34 {
            print("Rendering preview",n)
            fflush(stdout)
            let page = n >= 28 ? 0 : n < 13 ? n : [0,1,2,4,8,0,1,2,4,0,1,2,4,3,10][n-13]
            let dark = (13...21).contains(n) || n == 29 || n == 30
            model.prefs.language = n == 9 || (13...17).contains(n) || (22...27).contains(n) || n == 30 || n == 31 || n == 33 ? "en" : "zh-Hans"
            model.page = min(page,2)
            if n >= 28 {
                let target = root.appendingPathComponent("照片归档")
                try fm.createDirectory(at:target,withIntermediateDirectories:true)
                model.page = 3
                model.copies.sources = [Source(url:src)]
                model.copies.destination = target
                if n == 28 {
                    try fm.createDirectory(at:target.appendingPathComponent("纪录片"),withIntermediateDirectories:true)
                    try Data("old".utf8).write(to:target.appendingPathComponent("纪录片/山海纪行 · 第1集.mkv"),options:.withoutOverwriting)
                }
                let p = try e.planCopy(model.copies.sources,to:target,mode:.smart,options:model.copies.options)
                model.copies.preview = p
                model.copies.showingTransfers = n == 29 || n == 31
                var demo = try e.planCopy([Source(url:src)],to:target,mode:.physical)
                demo.size = 86_000_000_000
                demo.writes = demo.size
                model.copies.active = demo
                model.copies.queue = model.copies.showingTransfers ? [p] : []
                model.copies.progress = CopyProgress(file:"山海纪行 · 第 8 集.mkv",method:"直接读写",finished:7,logical:53_300_000_000,transferred:53_300_000_000)
                model.copies.rates = (0..<60).map{100_000_000 + sin(Double($0))*7_000_000}
            }
            if n >= 32 {
                let db = try TransferStore(root.appendingPathComponent("preview.sqlite"))
                if n == 32 {
                    var preview = model.copies.preview!
                    preview.persist = true
                    preview.verify = true
                    _ = try e.copy(preview,store:db)
                    try fm.moveItem(at:preview.items.first{$0.method != nil}!.entry.dst,to:root.appendingPathComponent("missing-example"))
                }
                model.copyRecords = try db.list()
                model.copyReviewID = model.copyRecords.first!.id
                model.copyReview = try e.reviewCopy(model.copyReviewID!,store:db,strict:true)
                model.page = 2
                model.showCopies = true
                model.copies.active = nil
                model.copies.queue = []
            }
            let base:AnyView
            switch page {
            case 0...2: base = AnyView(Shell(m:model))
            case 3: base = AnyView(RepairSheet(job:model.jobs[0],apply:{_ in}))
            case 10: base = AnyView(ScanSummary(m:model))
            default: base = AnyView(PreferencesView(m:model,tab:page==9 ? 3:page==11 ? 6:page==12 ? 5:page-4))
            }
            let view = NSHostingView(rootView:base.environment(\.locale,model.prefs.locale)
                .environment(\.colorScheme,dark ? .dark:.light).ignoresSafeArea())
            let size = page == 10 ? NSSize(width:600,height:540) : page >= 4 ? NSSize(width:760,height:520) : page == 3 ? NSSize(width:740,height:480) : NSSize(width:n >= 22 ? 980:1120,height:690)
            let w = NSWindow(contentRect:NSRect(origin:.zero,size:size),styleMask:[.borderless],backing:.buffered,defer:false)
            w.appearance = NSAppearance(named:dark ? .darkAqua:.aqua)
            w.contentView = view
            w.setContentSize(size)
            w.display()
            RunLoop.current.run(until:Date().addingTimeInterval(0.3))
            view.layoutSubtreeIfNeeded()
            let bitmap = view.bitmapImageRepForCachingDisplay(in:view.bounds)!
            view.cacheDisplay(in:view.bounds,to:bitmap)
            try bitmap.representation(using:.png,properties:[:])!.write(to:root.appendingPathComponent("\(n).png"))
            w.orderOut(nil)
        }
    }
}
