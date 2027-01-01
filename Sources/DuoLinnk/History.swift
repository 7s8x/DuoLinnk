import SwiftUI

struct History:View {
    @ObservedObject var m:Model
    @State var search = ""
    @State var filter = 0
    @State var forget = false
    @State private var detailFilter = 0
    @FocusState private var searchFocused:Bool
    @State private var matches:Set<UUID>?
    @State private var searchTask:Task<Void,Never>?
    @State private var searching = false
    @State var proposal:Job?
    var rows:[Job] {
        m.jobs.filter { j in
            (filter == 0 || (filter == 1 ? j.problems>0 || j.status != "成功" : j.verified == nil)) &&
            (matches?.contains(j.id) ?? true)
        }
    }
    private func updateSearch(_ term:String, jobs:[Job]) {
        searchTask?.cancel()
        guard !term.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty else {
            matches = nil; searching = false; return
        }
        let ui = m.ui
        searching = true
        searchTask = Task {
            do {try await Task.sleep(nanoseconds:150_000_000)} catch {return}
            let worker = Task.detached(priority:.userInitiated) {
                var ids = Set<UUID>()
                for job in jobs {
                    if Task.isCancelled {break}
                    if job.matchesHistory(term,ui:ui) {ids.insert(job.id)}
                }
                return ids
            }
            let ids = await withTaskCancellationHandler(operation:{await worker.value},onCancel:{worker.cancel()})
            guard !Task.isCancelled else {return}
            matches = ids
            searching = false
        }
    }
    var body:some View {
        let visible = rows
        VStack(spacing:12) {
            HStack {
                Picker("任务筛选",selection:$filter){ Text("全部任务").tag(0); Text("待处理").tag(1); Text("待核验").tag(2) }.labelsHidden().pickerStyle(.segmented).frame(width:258)
                Spacer()
                Button("核验全部"){m.verifyAll()}.disabled(m.jobs.isEmpty)
                SearchBox(prompt:"名称、路径、状态或创建日期",term:$search,focus:$searchFocused).frame(width:226)
                    .help("按创建日期搜索，例如 2026-12 或 2026-12-29")
                    .onReceive(m.focusSearch){page in if page == 2 {searchFocused = true}}
                if searching {ProgressView().controlSize(.small)}
            }
            if m.damagedLinkRecords > 0 {
                Text(m.ui.format("有 %lld 条硬链接历史损坏，已跳过并保留原始数据。",m.damagedLinkRecords)).foregroundColor(.attention)
            }
            if m.jobs.isEmpty {
                Empty(symbol:"clock.arrow.circlepath",title:"暂无任务",caption:"完成创建后，可在这里查看报告和重新核验").padding(.bottom,24)
            } else if visible.isEmpty {
                Empty(symbol:"magnifyingglass",title:"没有匹配的任务",caption:"请调整关键词或任务筛选条件")
            } else {
                Table(visible,selection:$m.selected) {
                    TableColumn("任务名称"){j in Label(j.name,systemImage:"folder.fill").lineLimit(1).help(j.name)}
                    TableColumn("创建时间"){j in Text(j.date.formatted(.dateTime.year().month().day().hour().minute().locale(m.prefs.locale)))}.width(165)
                    TableColumn("文件数"){j in Text(String(j.files.count))}.width(65)
                    TableColumn("创建结果"){ j in Text(LocalizedStringKey(j.status)) }.width(88)
                    TableColumn("最近核验"){j in Text(m.ui.message(j.summary)).foregroundColor(j.verified == nil ? .secondary:j.problems>0 ? .attention:.good)}.width(105)
                }.environment(\.defaultMinListRowHeight,36).tableStyle(.inset(alternatesRowBackgrounds:false)).clipShape(RoundedRectangle(cornerRadius:12)).frame(minHeight:95)
                if let j = visible.first(where:{$0.id == m.selected}) { details(j) }
            }
        }.observeValue(m.selected){_ in detailFilter = 0}
        .observeValue(search){term in updateSearch(term,jobs:m.jobs)}
        .observeValue(m.prefs.language){_ in updateSearch(search,jobs:m.jobs)}
        .onReceive(m.$jobs.dropFirst()){jobs in updateSearch(search,jobs:jobs)}
        .observeValue(visible.map(\.id)){ids in
            if let first = ids.first, !ids.contains(where:{$0 == m.selected}) {m.selected = first}
        }
    }
    @ViewBuilder func details(_ j:Job) -> some View {
        let items = j.inspection.filter{ detailFilter == 0 || (detailFilter == 1 ? $0.attention : $0.targetOnly) }
        VStack(alignment:.leading,spacing:8) {
            HStack {
                Text(j.name).font(.headline).lineLimit(1)
                if m.temporary.contains(j.id) { Text("仅本次会话").foregroundColor(.attention) }
                if let v = j.verified { Text(m.ui("核验")+" · "+v.formatted(.dateTime.year().month().day().hour().minute().locale(m.prefs.locale))).font(.caption).foregroundStyle(.secondary) }
                Spacer()
                Picker("明细筛选",selection:$detailFilter) {
                    Text("全部明细").tag(0)
                    Text("待处理").tag(1)
                    Text("目标额外").tag(2)
                }.labelsHidden().pickerStyle(.segmented).frame(width:224)
                Menu { Button("忘记记录…"){forget=true} } label:{Image(systemName:"ellipsis")}.frame(width:50).accessibilityLabel("任务操作")
            }
            if let s = j.sources.first {PathRow(url:s.url,label:m.ui.format("来源 · 共 %lld 项",j.sources.count))}
            PathRow(url:j.dest,label:"目标")
            let candidates = j.candidates.count
            let extras = j.extras
            Stats(values:[j.files.filter{$0.check=="仍关联"}.count,j.additions,candidates-j.additions,extras,max(0,j.problems-candidates-extras)], names:["仍有关联","新增待建","缺失待补","目标额外","其他待处理"],icons:["link","plus","doc.badge.ellipsis","doc.badge.plus","exclamationmark.triangle"])
            Divider()
            ScrollView {
                LazyVStack(spacing:9) {
                    if items.isEmpty { Text("没有匹配项").foregroundStyle(.secondary) }
                    ForEach(items.indices,id:\.self){ i in
                        let e = items[i]
                        HStack {
                            Image(systemName:e.dir ? "folder":"doc")
                            Text(String(e.dst.path.dropFirst(j.dest.path.count))).lineLimit(1).help(e.targetOnly ? e.dst.path : e.src.path+" → "+e.dst.path)
                            Spacer()
                            Text(m.ui.message(e.result)).lineLimit(1).help(m.ui.message(e.result))
                            Text(LocalizedStringKey(e.check)).foregroundColor(e.check=="仍关联" ? .good:.attention)
                            Button { NSWorkspace.shared.activateFileViewerSelecting([fact(e.dst) == nil ? e.src:e.dst]) } label:{ Image(systemName:"folder") }.buttonStyle(.plain).help("在 Finder 中显示").accessibilityLabel("在 Finder 中显示")
                            if let backup = e.linkBackup {
                                Button {NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath:backup)])}
                                label:{Image(systemName:"archivebox")}.help(m.ui("原文件备份")+" · "+backup)
                            }
                            Button("查询"){m.scan([e.targetOnly || fact(e.src) == nil ? e.dst:e.src])}.buttonStyle(.link)
                        }
                    }
                }
            }.frame(height:94)
        }.padding(16).card()
        HStack {
            if detailFilter == 2 { Text("额外文件仅供查看，不会删除或补链。").foregroundStyle(.secondary) }
            else if let n = j.repairCount, let date = j.lastRepair { Text(m.ui.format("上次补建 %lld 项",n)+" · "+date.formatted(.dateTime.month().day().hour().minute().locale(m.prefs.locale))).foregroundStyle(.secondary) }
            else { Text("核验来源新增和目标额外文件").foregroundStyle(.secondary) }
            Spacer()
            Button("重新核验"){m.verify(j)}
            Button("预览补链 (\(j.candidates.count))"){proposal = j}.buttonStyle(.borderedProminent).disabled(j.candidates.isEmpty)
        }.padding(.bottom,14).sheet(item:$proposal){ job in RepairSheet(job:job){ entries in proposal = nil; m.repair(job,entries:entries) }.environment(\.locale,m.prefs.locale) }.alert(m.ui("忘记这条历史记录？"),isPresented:$forget) {
            Button(m.ui("取消"),role:.cancel){}
            Button(m.ui("忘记"),role:.destructive) {
                do { if m.temporary.remove(j.id) == nil { try Store().forget(j.id) }; m.jobs.removeAll{$0.id==j.id};m.selected=m.jobs.first?.id }
                catch {m.error=error.localizedDescription}
            }
        } message:{Text(m.ui("只移除记录，保留所有文件和硬链接。"))}
    }
}

struct RepairSheet:View {
    @Environment(\.dismiss) var dismiss
    let job:Job
    let apply:([Entry])->Void
    @State private var chosen = Set<String>()
    var body:some View {
        let rows = job.candidates
        let selected = rows.filter{chosen.contains($0.dst.path)}
        VStack(alignment:.leading,spacing:14) {
            Text("补链预览").font(.title2.bold())
            Text("只为勾选的文件创建硬链接和必要的父目录。已有目标、身份不同或无法访问的项目不会被替换。")
                .foregroundStyle(.secondary)
            HStack {
                Button("全选"){chosen = Set(rows.map{$0.dst.path})}
                Button("仅目标缺失"){chosen = Set(rows.filter{$0.check=="目标缺失"}.map{$0.dst.path})}
                Button("清空选择"){chosen.removeAll()}
                Spacer()
                Text("已选 \(selected.count) / \(rows.count)")
            }
            List(rows,id:\.dst.path) { entry in
                HStack {
                    Toggle("",isOn:Binding(get:{chosen.contains(entry.dst.path)},set:{ yes in
                        if yes {chosen.insert(entry.dst.path)} else {chosen.remove(entry.dst.path)}
                    })).labelsHidden().accessibilityLabel(entry.dst.lastPathComponent)
                    VStack(alignment:.leading,spacing:4) {
                        Text(entry.src.path).lineLimit(1).truncationMode(.middle).help(entry.src.path)
                        Text("→ "+entry.dst.path).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle).help(entry.dst.path)
                    }
                    Spacer()
                    Text(LocalizedStringKey(entry.check)).foregroundColor(entry.check=="新增文件" ? .blue:.attention)
                }.padding(.vertical,4)
            }.card()
            HStack {
                Text("执行前再次检查文件身份和目标状态。").font(.caption)
                Spacer()
                Button("取消"){dismiss()}.keyboardShortcut(.cancelAction)
                Button("确认补建 \(selected.count) 项"){apply(selected)}.buttonStyle(.borderedProminent).disabled(selected.isEmpty)
            }
        }.padding(24).frame(width:740,height:480).background(Color(nsColor:.windowBackgroundColor))
    }
}
