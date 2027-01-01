import SwiftUI
import Combine

@MainActor final class Model: ObservableObject {
    static let shared = Model()
    @Published var pair:[URL?] = [nil,nil]
    var incoming:[URL] = []
    var pendingOpen:Task<Void,Never>?
    @Published var prefs = Preferences() {
        didSet {
            if oldValue.record && !prefs.record {
                for i in links.queue.indices {links.queue[i].record = false}
                for i in copies.queue.indices where !copies.queue[i].recovery {
                    copies.queue[i].persist = false
                    copies.queue[i].resume = false
                }
            }
            if savePreferences {prefs.save()}
            if prefs.recursive != oldValue.recursive && inputs.isEmpty { deep = prefs.recursive }
            if prefs.destination != oldValue.destination && (dest == nil || dest?.path == oldValue.destination) {
                dest = prefs.defaultDestination
                plan = nil
            }
            if prefs.skipHidden != oldValue.skipHidden || prefs.stopOnConflict != oldValue.stopOnConflict { plan = nil }
        }
    }
    var temporary = Set<UUID>()
    var persisted:[Job] { jobs.filter{!temporary.contains($0.id)} }
    var saveHistory:(Job)throws->Void {
        let excluded = temporary
        return { j in if !excluded.contains(j.id) {try Store().save(j)} }
    }
    var allScopes:[URL] {
        var seen = Set<String>()
        return (scopes + prefs.folders.map{URL(fileURLWithPath:$0,isDirectory:true)}).filter{seen.insert($0.path).inserted}
    }
    @Published var showCopies = false
    @Published var linkHistoryView = UUID()
    @Published var damagedLinkRecords = 0
    @Published var damagedCopyRecords = 0
    @Published var copyRecords = [TransferRecord]()
    @Published var copyReview:CopyReview?
    @Published var copyReviewID:UUID?
    let transferFile:URL?
    @Published var copies = CopyWorkspace()
    var copyGate = CopyGate()
    var copyScan:Task<Void,Never>?
    var copyTask:Task<Void,Never>?
    @Published var page = Preferences().start
    let focusSearch = PassthroughSubject<Int,Never>()
    @Published var busy = ""
    @Published var error = ""
    @Published var inputs:[URL] = []
    @Published var scopes:[URL] = []
    @Published var deep = true
    @Published var compare = false
    @Published var report = ScanReport(hits:[])
    @Published var results = QueryRows()
    @Published var filtering = false
    @Published var order:[KeyPathComparator<Hit>] = [] {didSet { refreshRows() }}
    private var filterTask:Task<Void,Never>?
    private var revision = 0
    @Published var selection = Set<String>()
    @Published var partial = false
    @Published var filter = 0 { didSet { refreshRows() } }
    @Published var search = "" { didSet { refreshRows(delay:true) } }
    @Published var sources:[Source] = []
    @Published var dest:URL?
    @Published var links = LinkWorkspace()
    var linkTask:Task<Void,Never>?
    var linkGate = CopyGate()
    @Published var conversions = [String:LinkComparison]()
    @Published var linkHidden:Bool?
    @Published var linkStrict:Bool?
    @Published var linkStorage:StorageCheck?
    @Published var plan:Job? {didSet {conversions = [:]}}
    @Published var jobs:[Job] = []
    @Published var selected:UUID?
    var time = Date()
    var task:Task<Void,Never>?
    var ui:AppText {prefs.ui}
    var running:Bool { !busy.isEmpty }
    var visible:[Hit] {results.rows}
    func refreshRows(delay:Bool = false) {
        revision += 1
        filterTask?.cancel()
        guard !report.hits.isEmpty else {results = QueryRows(); filtering = false;return}
        filtering = true
        let hits = report.hits, mode = filter, term = search, sort = order, token = revision
        filterTask = Task.detached(priority:.userInitiated) {
            do {
                if delay {try await Task.sleep(nanoseconds:160_000_000)}
                let rows = try QueryRows.make(hits,filter:mode,search:term,order:sort)
                await MainActor.run {
                    guard self.revision == token else {return}
                    self.results = rows
                    self.filtering = false
                    self.selection = self.selection.filter{rows.index[$0] != nil}
                    if self.selection.isEmpty,let first = rows.rows.first { self.selection = [first.id] }
                }
            } catch { return }
        }
    }
    var scopeText = ""
    private let savePreferences:Bool
    init(load:Bool = true, transferFile:URL? = nil) {
        self.transferFile = transferFile ?? (load ? TransferStore.location:nil)
        savePreferences = load
        guard load else { return }
        prefs = Preferences.load()
        page = prefs.start; deep = prefs.recursive; dest = prefs.defaultDestination
        refreshCopyHistory()
        do { jobs = try Store().load {self.damagedLinkRecords += 1}; selected = jobs.first?.id }
        catch { self.error = error.localizedDescription }
    }
    func perform<T>(_ status:String,_ work:@escaping (Engine)throws->T, finish:@escaping (T,Bool)->Void) {
        guard !running else { return }
        busy = ui(status)
        let engine = Engine(ui:ui) { text in Task { @MainActor in if self.running { self.busy = text } } }
        task = Task.detached(priority:.userInitiated) {
            do {
                let result = try work(engine)
                let cancelled = Task.isCancelled
                await MainActor.run { self.busy = ""; self.task = nil; finish(result,cancelled) }
            } catch {
                await MainActor.run {
                    self.task = nil
                    self.busy = ""
                    if !(error is CancellationError) { self.error = error.localizedDescription; CompletionNotice.send(self,"任务未完成，请打开应用查看详情。") }
                }
            }
        }
    }
    func scan(_ urls:[URL]? = nil) {
        guard !running else { return }
        report = ScanReport(hits:[]); refreshRows()
        if let urls {
            inputs = urls; deep = prefs.recursive
            compare = false; filter = 0; search = ""; page = 0
        }
        guard !inputs.isEmpty else { return }
        let roots = inputs, recursive = deep, extra = allScopes
        scopeText = (roots+extra).map(\.path).joined(separator:" · ")
        let history = prefs.historyPaths ? jobs:[]
        selection = []; partial = false; time = Date()
        perform("正在查询…",{ engine in
            engine.report(roots,deep:recursive,scopes:extra,history:history)
        }) { report,cancel in
            self.report = report; self.partial = cancel
            if !cancel {CompletionNotice.send(self,self.ui.format("查询完成 · %lld 个文件",report.stats.total))}
            if cancel {self.order = []} else {self.refreshRows()}
        }
    }
    func preview() {
        links.showing = false
        plan = nil
        guard let d = dest, !sources.isEmpty else { return }
        let s = sources, hidden = linkHidden ?? prefs.skipHidden
        perform("正在预检…",{engine in
            (try engine.plan(s,d,skipHidden:hidden),try StorageCheck.inspect(d))
        }) { result,cancelled in
            guard !cancelled, self.sources == s, self.dest == d, hidden == (self.linkHidden ?? self.prefs.skipHidden) else {return}
            self.linkStorage = result.1
            self.plan = result.0
        }
    }
    func add(_ urls:[URL]) {
        for url in urls where !sources.contains(where:{$0.url.path == url.path}) { sources.append(Source(url:url)) }
        preview()
    }
    func carry(_ ids:Set<String>? = nil) {
        var existing = Set(sources.map{$0.url.path})
        for h in results.selection(ids ?? selection) where h.count==1 && h.warning.isEmpty {
            let u = h.paths[0]
            guard existing.insert(u.path).inserted else { continue }
            let root = inputs.first{inside(u,$0) && u.path != $0.path}
            let prefix = root.map{u.deletingLastPathComponent().pathComponents.dropFirst($0.pathComponents.count).joined(separator:"/")} ?? ""
            sources.append(Source(url:u,prefix:prefix))
        }
        page = 1; preview()
    }
    func verify(_ j:Job) {
        let save = saveHistory
        perform("核验中…",{ e in
            let updated = try e.verify(j)
            try save(updated)
            return updated
        }) { job,_ in
            CompletionNotice.send(self,self.ui("核验完成")+" · "+self.ui.message(job.summary))
            if let i = self.jobs.firstIndex(where:{$0.id == job.id}) { self.jobs[i] = job }
        }
    }
    func export() {
        let p = NSSavePanel()
        p.nameFieldStringValue = "DuoLinnk.csv"
        p.message = ui("报告包含本地路径，请谨慎分享。")
        if p.runModal() == .OK, let u = p.url {
            guard fact(u) == nil else { self.error = "请选择新的文件名，避免覆盖已有文件。"; return }
            let rows = visible, scope = scopeText + (partial ? ui("（部分结果）"):""), date = time, language = ui
            perform("正在导出…",{ _ in
                let data = Data(csv(rows,scope:scope,date:date,ui:language).utf8)
                try Task.checkCancellation()
                try data.write(to:u,options:.withoutOverwriting)
            }) { _,_ in }
        }
    }
}

extension Model {
    func verifyAll() {
        let pending = jobs, save = saveHistory
        perform("正在核验全部任务…",{ engine in
            try engine.verifyBatch(pending,save:save)
        }) { updates,cancel in
            if !cancel {CompletionNotice.send(self,self.ui.format("批量核验完成 · %lld 项",updates.count))}
            self.jobs = self.jobs.map{updates[$0.id] ?? $0}
            self.error = self.ui(cancel ? "已停止" : "核验完成") + " · " + self.ui.format("%lld/%lld 个任务，%lld 个文件可预览补链。",updates.count,pending.count,updates.values.reduce(0){$0+$1.candidates.count})
        }
    }

    func repair(_ job:Job, entries:[Entry]) {
        let save = saveHistory
        perform("重新检查补链清单…",{ engine in
            try engine.repair(job,approved:entries,save:save)
        }) { report,cancel in
            if let i = self.jobs.firstIndex(where:{$0.id == report.job.id}) { self.jobs[i] = report.job }
            if !cancel {CompletionNotice.send(self,self.ui.format("已补建 %lld 项",report.count))}
            let detail = report.failed.prefix(4).joined(separator:"\n")
            self.error = self.ui(cancel ? "已取消，请重新核验" : "补链后已核验") + " · " + self.ui.format("成功 %lld 项，未完成 %lld 项。",report.count,report.failed.count) + "\n" + detail
        }
    }
}
