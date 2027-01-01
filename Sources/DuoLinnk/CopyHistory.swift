import SwiftUI

extension Model {
    func refreshCopyHistory() {
        guard let file = transferFile else {return}
        do {
            let listing = try TransferStore(file).listing()
            copyRecords = listing.records
            damagedCopyRecords = listing.damaged
            if !copyRecords.contains(where:{$0.id == copyReviewID}) {copyReviewID = nil; copyReview = nil}
            if copyReviewID == nil {copyReviewID = copyRecords.first?.id}
        } catch {self.error = error.localizedDescription}
    }

    func inspectCopy(_ id:UUID, strict:Bool) {
        guard let file = transferFile, copies.count == 0, !running else {return}
        copyReview = nil
        perform(strict ? "正在校验…":"正在预检…",{ engine in
            let store = try TransferStore(file)
            let result = try engine.reviewCopy(id,store:store,strict:strict)
            if strict, var record = try store.list().first(where:{$0.id == id}) {
                let matched = result.states.values.filter{$0 == "校验通过"}.count
                record.checkedAt = Date()
                record.checkedCount = matched
                record.checkedIssues = max(0,record.total - matched)
                try store.save(record)
            }
            return result
        }) { result,cancelled in
            if !cancelled && self.copyReviewID == id {self.copyReview = result; self.refreshCopyHistory()}
        }
    }

    func repairCopy(_ selected:Set<String>) {
        guard let review = copyReview, copyReviewID == review.plan.id, copies.count == 0 else {return}
        do {
            let p = try review.selection(selected)
            if let tool = p.rsync {
                let trusted = RsyncTool.available + [copies.options.rsyncPath].compactMap{$0}
                guard trusted.contains(where:{URL(fileURLWithPath:$0).resolvingSymlinksInPath().path == tool.path})
                else {throw Failure("请先在复制页面重新选择可信的 rsync")}
            }
            copies.queue.append(p)
            copies.showingTransfers = true
            copyReview = nil
            page = 3
            runNextCopy()
        } catch {self.error = error.localizedDescription}
    }
}

struct CopyHistory:View {
    @ObservedObject var m:Model
    @State private var search = ""
    @FocusState private var focused:Bool
    @State private var selection = Set<String>()
    @State private var forget = false
    @State private var confirm = false
    @State private var problems = false

    private var records:[TransferRecord] {
        m.copyRecords.filter {search.isEmpty || ($0.title + m.ui($0.status)).localizedCaseInsensitiveContains(search)}
    }
    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            HStack {
                Text("复制历史").font(.headline)
                Spacer()
                SearchBox(prompt:"搜索名称或状态",term:$search,focus:$focused).frame(width:220)
                    .onReceive(m.focusSearch){if $0 == 2 {focused = true}}
                Button("刷新"){m.refreshCopyHistory()}
            }
            if m.damagedCopyRecords > 0 {
                Text(m.ui.format("有 %lld 条复制历史摘要损坏，已跳过并保留原始数据。",m.damagedCopyRecords)).foregroundStyle(.orange)
            }
            if records.isEmpty {
                Empty(symbol:"doc.on.doc",title:"暂无复制记录",caption:"启用历史记录后，已启动的复制任务会显示在这里。")
            } else {
                Table(records,selection:$m.copyReviewID) {
                    TableColumn("任务名称"){row in Text(row.title).lineLimit(1).truncationMode(.middle).help(row.title)}
                    TableColumn("创建时间"){row in Text(row.date.formatted(.dateTime.year().month().day().hour().minute().locale(m.prefs.locale)))}.width(155)
                    TableColumn("文件数"){row in Text(String(row.total))}.width(62)
                    TableColumn("状态"){row in Text(m.ui(row.status))}.width(120)
                }.frame(minHeight:95,maxHeight:m.copyReview == nil ? .infinity:165).clipShape(RoundedRectangle(cornerRadius:12))
                if let row = records.first(where:{$0.id == m.copyReviewID}) {
                    HStack {
                        Text(m.ui.format("上次校验 %lld · 累计重试 %lld",row.verified,row.retries)).foregroundStyle(.secondary)
                        Spacer()
                        Button("忘记记录"){forget = true}
                        Button("SHA-256 核验"){inspect(row,true)}
                        Button("预览补传"){inspect(row,false)}.buttonStyle(.borderedProminent)
                    }.disabled(m.copies.count != 0)
                    if let date = row.checkedAt {
                        Text(date.formatted(.dateTime.month().day().hour().minute().locale(m.prefs.locale))+" · "+m.ui.format("SHA-256 通过 %lld · 未通过或缺失 %lld",row.checkedCount ?? 0,row.checkedIssues ?? 0))
                            .font(.caption).foregroundStyle(.secondary)
                    }
                    if !row.detail.isEmpty { Text(m.ui.message(row.detail)).foregroundColor(.attention).lineLimit(1).help(row.detail) }
                    if let r = m.copyReview, r.plan.id == row.id { details(r) }
                    else if m.copies.count > 0 {Text("请等待复制队列完成后再核验。").foregroundStyle(.secondary)}
                }
            }
        }.padding(.bottom,16)
        .observeValue(search){_ in selection = []}
        .observeValue(m.copyReviewID){ _ in m.copyReview = nil; selection = [] }
        .alert("忘记复制记录？",isPresented:$forget) {
            Button("取消",role:.cancel){}
            Button("忘记记录",role:.destructive){
                guard let file = m.transferFile, let id = m.copyReviewID, m.copies.count == 0 else {return}
                do {
                    try TransferStore(file).forget(id)
                    m.copyReviewID = nil
                    m.copyReview = nil
                    m.refreshCopyHistory()
                } catch {m.error = error.localizedDescription}
            }
        } message:{Text("将移除记录及续传信息，不删除目标文件和已有临时文件。")}
        .alert("确认补传？",isPresented:$confirm) {
            Button("取消",role:.cancel){}
            Button("开始补传"){m.repairCopy(selection)}
        } message:{Text(m.ui.format("仅补传所选 %lld 项，不覆盖已有文件。",selection.count))}
    }
    private func inspect(_ row:TransferRecord,_ strict:Bool) {
        selection = []
        problems = false
        m.inspectCopy(row.id,strict:strict)
    }
    private func details(_ r:CopyReview) -> some View {
        VStack(alignment:.leading,spacing:10) {
            Text(r.plan.dest.path).font(.caption).lineLimit(1).truncationMode(.middle).help(r.plan.dest.path)
            HStack {
                Text(m.ui.format("可补传 %lld 项",r.eligible.count)).bold()
                Spacer()
                Toggle("仅可补传",isOn:$problems).toggleStyle(.checkbox)
                Button("仅选失败项"){selection = r.retryable}.disabled(r.retryable.isEmpty)
                Button("全选"){selection = r.eligible}
                Button("取消全选"){selection = []}
            }
            List(problems ? r.order.filter{r.eligible.contains($0)} : r.order,id:\.self) { path in
                HStack {
                    Toggle("选择",isOn:Binding(get:{selection.contains(path)},set:{value in
                        if value {selection.insert(path)} else {selection.remove(path)}
                    })).labelsHidden().toggleStyle(.checkbox).disabled(!r.eligible.contains(path))
                    Text(String(path.dropFirst(r.plan.dest.path.count))).lineLimit(1).truncationMode(.middle).help(path)
                    Spacer()
                    if let n = r.resumed[path] {Text(bytes(n)).foregroundStyle(.secondary)}
                    if let backup = r.events[path]?.backup {
                        Button {NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath:backup)])} label:{
                            Image(systemName:"folder")
                        }.help(m.ui("原文件备份")+" · "+backup)
                    }
                    if let failure = r.events[path]?.failure {Image(systemName:"exclamationmark.triangle").foregroundColor(.attention).help(m.ui.message(failure))}
                    Text(m.ui.message(r.states[path] ?? "")).foregroundColor(r.eligible.contains(path) ? .attention:.primary)
                }
            }.frame(minHeight:100).clipShape(RoundedRectangle(cornerRadius:10))
            HStack {
                Text("续传前会核对来源、卷和已写入内容。").font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button(m.ui.format("补传 %lld 项",selection.count)){confirm = true}
                    .buttonStyle(.borderedProminent).disabled(selection.isEmpty || m.copies.count != 0)
            }
        }
    }
}
