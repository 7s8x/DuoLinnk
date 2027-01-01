import SwiftUI

struct CopySummary:Identifiable {
    let id = UUID()
    let title:String
    let status:String
    let progress:CopyProgress
    let skipped:Int
    let fallback:[Source]
    let dest:URL
    let skipHidden:Bool
    let attributes:Bool
}

struct CopyWorkspace {
    var sources = [Source]()
    var destination:URL?
    var attributes = true
    var skipHidden = false
    var resume = true
    var retry = true
    var verify = false
    var options = CopyOptions(incremental:true)
    var automatic:Bool {
        mode == .smart && options.incremental && !options.strict && options.rsyncPath == nil &&
            attributes && !skipHidden && resume && retry && !verify
    }
    mutating func resetOptions() {
        let defaults = CopyWorkspace()
        mode = defaults.mode
        options = defaults.options
        attributes = defaults.attributes
        skipHidden = defaults.skipHidden
        resume = defaults.resume
        retry = defaults.retry
        verify = defaults.verify
    }
    var mode = CopyMode.smart
    var preview:CopyPlan?
    var planning = false
    var problem = ""
    var revision = UUID()
    var showingTransfers = false
    var queue = [CopyPlan]()
    var active:CopyPlan?
    var progress = CopyProgress()
    var completed = [CopySummary]()
    var cancelling = false
    var paused = false
    var lastTime = 0.0
    var lastBytes:Int64 = 0
    var rates = [Double]()
    var count:Int { queue.count + (active == nil ? 0 : 1) }
    var fraction:Double {
        guard let p = active else {return 0}
        if p.size > 0 {return min(1,Double(progress.logical)/Double(p.size))}
        return Double(progress.finished + progress.directories)/Double(max(1,p.count+p.folders))
    }
    var speed:String { rates.last.map {bytes(Int64($0)) + "/s"} ?? "—" }
    var remaining:String {
        guard let p = active, let rate = rates.last, rate > 0 else {return "—"}
        let seconds = ceil(Double(max(0,p.writes-p.savedBytes-progress.transferred))/rate)
        return String(format:"%02d:%02d:%02d",Int(seconds)/3600,Int(seconds)/60%60,Int(seconds)%60)
    }
    mutating func record(_ sample:CopyProgress) {
        progress = sample
        let now = ProcessInfo.processInfo.systemUptime, elapsed = now-lastTime
        if elapsed >= 1 {
            rates.append(Double(max(0,sample.transferred-lastBytes))/elapsed)
            if rates.count > 60 {rates.removeFirst()}
            lastTime = now
            lastBytes = sample.transferred
        }
    }
}
func bytes(_ value:Int64) -> String {
    if value < 1000 {return String(value) + " B"}
    let scale = min(4,Int(log10(Double(value))/3))
    return String(format:"%.1f",Double(value)/pow(1000.0,Double(scale))) + [" B"," KB"," MB"," GB"," TB"][scale]
}

extension Model {
    func addCopies(_ items:[Source]) {
        var paths = Set(copies.sources.map{$0.url.path})
        for s in items where paths.insert(s.url.path).inserted {copies.sources.append(s)}
        copies.showingTransfers = false
        page = 3
        preflightCopy()
    }
    func carryCopies(_ urls:[URL]) {
        addCopies(urls.map { u in
            let root = inputs.first{inside(u,$0) && u.path != $0.path}
            let prefix = root.map {u.deletingLastPathComponent().pathComponents.dropFirst($0.pathComponents.count).joined(separator:"/")} ?? ""
            return Source(url:u,prefix:prefix)
        })
    }
    func preflightCopy() {
        copyScan?.cancel()
        copies.revision = UUID()
        copies.preview = nil
        copies.problem = ""
        copies.planning = false
        let roots = copies.sources, rev = copies.revision, attrs = copies.attributes
        let options = copies.options, database = prefs.record ? transferFile : nil
        let mode = copies.mode, hidden = copies.skipHidden
        guard !roots.isEmpty, let dest = copies.destination else {return}
        copies.planning = true
        copyScan = Task.detached(priority:.userInitiated) {
            do {
                let history = options.incremental ? try database.map {try TransferStore($0)} : nil
                let plan = try Engine().planCopy(roots,to:dest,mode:mode,attributes:attrs,skipHidden:hidden,options:options,history:history)
                await MainActor.run {
                    guard rev == self.copies.revision else {return}
                    self.copies.preview = plan
                    self.copies.planning = false
                }
            } catch {
                await MainActor.run {
                    guard rev == self.copies.revision else {return}
                    self.copies.problem = error.localizedDescription
                    self.copies.planning = false
                }
            }
        }
    }
    func enqueueCopy(confirmed:UUID? = nil) {
        guard var p = copies.preview, p.ready, p.replacements.isEmpty || confirmed == p.id else {return}
        p.persist = prefs.record && transferFile != nil
        p.resume = p.persist && copies.resume && p.hasStreams
        p.retry = copies.retry
        p.verify = copies.verify || p.rsync != nil
        copies.queue.append(p)
        copies.resetOptions()
        copies.sources = []
        copies.preview = nil
        copies.showingTransfers = true
        runNextCopy()
    }
    func runNextCopy() {
        guard copies.active == nil, !copies.queue.isEmpty else {return}
        let p = copies.queue.removeFirst()
        copies.active = p
        copies.cancelling = false
        copies.paused = false
        let gate = CopyGate()
        copyGate = gate
        copies.progress = CopyProgress()
        copies.lastTime = ProcessInfo.processInfo.systemUptime
        copies.lastBytes = 0
        copies.rates = []
        let language = ui, db = transferFile
        copyTask = Task.detached(priority:.userInitiated) {
            let final:CopyProgress
            do {
                let store = p.persist ? try db.map { try TransferStore($0) } : nil
                final = try Engine(ui:language).copy(p,gate:gate,store:store) { sample in
                    Task { @MainActor in
                        if self.copies.active?.id == p.id {self.copies.record(sample)}
                    }
                }
            } catch {
                final = CopyProgress(failed:1,notes:[language.message(error.localizedDescription)])
            }
            let status = Task.isCancelled ? "已取消" : final.failed > 0 ? "复制有错误" : (final.recoveryStatus ?? "复制完成")
            await MainActor.run {
                self.copies.completed.insert(CopySummary(title:p.title,status:status,progress:final,skipped:p.skipped,
                    fallback:final.needsFallback ? p.sources : [],dest:p.dest,skipHidden:p.skipHidden,attributes:p.attributes),at:0)
                self.copies.active = nil
                self.copyTask = nil
                if p.persist {self.refreshCopyHistory()}
                CompletionNotice.send(self,language(status))
                self.runNextCopy()
            }
        }
    }
    func pauseCopy() {
        copies.paused.toggle()
        copyGate.setPaused(copies.paused)
        copies.lastTime = ProcessInfo.processInfo.systemUptime
        copies.lastBytes = copies.progress.transferred
    }
    func cancelCopy() {
        copies.cancelling = true
        copyTask?.cancel()
        copyGate.setPaused(false)
    }
    func selectWorkspace(_ index:Int) {
        if index == 1 && page != 1 && sources.isEmpty {links.showing = links.count > 0}
        if index == 3 && page != 3 {copies.showingTransfers = copies.count > 0}
        page = index
    }
}
