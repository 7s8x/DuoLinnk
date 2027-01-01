import Foundation

struct LinkRequest:Identifiable {
    let plan:Job
    var record:Bool
    let approved:[String:LinkComparison]
    let total:Int
    var id:UUID {plan.id}
}

struct LinkSummary:Identifiable {
    let id:UUID
    let title:String
    let status:String
    let counts:LinkProgress
    let backups:[String]
    let message:String
}

struct LinkWorkspace {
    var showing = false
    var active:LinkRequest?
    var queue = [LinkRequest]()
    var results = [LinkSummary]()
    var paused = false, hold = false, cancelling = false
    var sample = LinkProgress()
    var rates = [Double]()
    var lastTime = 0.0, lastMade = 0
    var count:Int {queue.count + (active == nil ? 0:1)}
    var fraction:Double {
        guard let active else {return 0}
        return min(1,Double(sample.done)/Double(max(1,active.plan.entries.count)))
    }
    var speed:Int {Int((rates.last ?? 0).rounded())}
    var remaining:Int {Int(ceil(Double(max(0,(active?.total ?? 0)-sample.made))/Double(max(1,speed))))}
    mutating func record(_ value:LinkProgress) {
        guard value.done >= sample.done else {return}
        sample = value
        let now = ProcessInfo.processInfo.systemUptime
        if !paused && now-lastTime >= 1 {
            rates.append(Double(value.made-lastMade)/(now-lastTime))
            if rates.count > 60 {rates.removeFirst()}
            lastMade = value.made
            lastTime = now
        }
    }
}

extension Model {
    func resetLinks() {
        sources = []
        dest = prefs.defaultDestination
        plan = nil
        linkHidden = nil
        linkStrict = nil
    }

    func enqueueLinks(confirmed:UUID? = nil) {
        guard !running,let job = plan, job.sources == sources, job.dest == dest,
              conversions.isEmpty || confirmed == job.id else {return}
        let unresolved = job.entries.contains{$0.conflict && conversions[$0.dst.path] == nil}
        if unresolved && (linkStrict ?? prefs.stopOnConflict) {return}
        let total = job.entries.filter{$0.result == "待创建"}.count + conversions.count
        guard total > 0 || job.entries.contains(where:{$0.result == "目录"}) else {return}
        links.queue.append(LinkRequest(plan:job,record:prefs.record,approved:conversions,total:total))
        resetLinks()
        links.showing = true
        nextLinks()
    }

    func nextLinks() {
        guard links.active == nil, !links.hold, !links.queue.isEmpty else {return}
        let request = links.queue.removeFirst(), gate = CopyGate(), language = ui
        links.active = request
        links.paused = false
        links.cancelling = false
        links.sample = LinkProgress()
        links.rates = []
        links.lastMade = 0
        links.lastTime = ProcessInfo.processInfo.systemUptime
        linkGate = gate
        linkTask = Task.detached(priority:.userInitiated) {
            var latest = request.plan
            var counts = LinkProgress()
            var message = ""
            let control = LinkControl(approved:request.approved,gate:gate) { progress in
                counts = progress
                Task { @MainActor in
                    if self.links.active?.id == request.id {self.links.record(progress)}
                }
            }
            do {
                latest = try Engine(ui:language).execute(request.plan,control:control) { snapshot in
                    if request.record {
                        do {try Store().save(snapshot)}
                        catch {latest = snapshot; latest.checkpoint = nil; throw error}
                    }
                }
            } catch {
                latest.status = "中断"
                message = language.message(error.localizedDescription)
            }
            let job = latest
            let result = LinkSummary(id:job.id,title:job.name,status:job.status,counts:counts,
                backups:job.entries.compactMap{e in e.linkBackup.map{e.dst.path+" → "+$0}},message:message)
            await MainActor.run {
                if !request.record || !result.message.isEmpty {self.temporary.insert(job.id)}
                self.jobs.insert(job,at:0)
                self.links.results.insert(result,at:0)
                self.links.active = nil
                self.links.paused = false
                self.links.cancelling = false
                if self.links.queue.isEmpty {self.links.hold = false}
                self.linkTask = nil
                CompletionNotice.send(self,language("创建任务")+" · "+language(job.status))
                self.nextLinks()
            }
        }
    }

    func pauseLinks(_ pause:Bool, all:Bool = false) {
        if all || !pause {links.hold = pause}
        links.paused = pause
        links.lastTime = ProcessInfo.processInfo.systemUptime
        links.lastMade = links.sample.made
        linkGate.setPaused(pause)
        if !pause {nextLinks()}
    }

    func removeWaitingLink(_ id:UUID) {
        links.queue.removeAll{$0.id == id}
        if links.count == 0 {links.hold = false; links.paused = false}
    }

    func cancelLinks() {
        guard linkTask != nil else {return}
        links.cancelling = true
        linkTask?.cancel()
        linkGate.setPaused(false)
    }

    func openLinkHistory(_ id:UUID? = nil) {
        linkHistoryView = UUID()
        showCopies = false
        selected = id ?? jobs.first?.id
        page = 2
    }
}

extension Model {
    func continueLinks(_ old:Job) {
        guard !running, links.count == 0, old.resumable else {return}
        let draft = sources, folder = dest, history = jobs
        perform("正在预检…",{ engine in
            (try engine.continuationPlan(old,history:history),try StorageCheck.inspect(old.dest))
        }) { result,cancel in
            guard !cancel, self.sources == draft, self.dest == folder else {return}
            if result.0.entries.allSatisfy({$0.result == "合并" || $0.result == "已关联"}) {
                self.error = self.ui("所有项目已就位，无需继续创建")
                return
            }
            self.sources = old.sources
            self.dest = old.dest
            self.linkHidden = old.skipHidden == true
            self.linkStrict = nil
            self.linkStorage = result.1
            self.plan = result.0
            self.links.showing = false
            self.page = 1
        }
    }

    func restoreLinkOriginal(_ row:Entry, job:Job) {
        guard !running, links.count == 0 else {return}
        let save = saveHistory
        perform("正在恢复原件…",{ engine in
            try engine.restoreOriginal(row,job:job)
            let updated = job.recordingRestore(row)
            do {try save(updated);return (updated,true)}
            catch {return (updated,false)}
        }) { result,_ in
            if let i = self.jobs.firstIndex(where:{$0.id == job.id}) { self.jobs[i] = result.0 }
            self.error = self.ui(result.1 ? "已恢复原件，请重新核验" : "原件已恢复，但历史保存失败，请重新核验")
        }
    }
}
