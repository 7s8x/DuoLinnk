import SwiftUI

struct Query:View {
    @ObservedObject var m:Model
    @State var showReport = false
    @State var scopeSheet = false
    @FocusState var focus:Bool
    var body:some View {
        VStack(spacing:0) {
            if m.compare { comparison }
            else if m.inputs.isEmpty {
                Empty(symbol:"folder.badge.questionmark",title:"拖入文件或文件夹",caption:"点击选择，查询硬链接数量和关联路径")
                    .onTapGesture { choose() }
                    .accessibilityElement(children:.combine).accessibilityAddTraits(.isButton)
                    .accessibilityAction { choose() }.padding(.bottom,16)
                if !m.prefs.scanFolder.isEmpty {
                    Button { m.scan([URL(fileURLWithPath:m.prefs.scanFolder,isDirectory:true)]) } label: {
                        Label("扫描默认目录",systemImage:"folder")
                    }.help(m.prefs.scanFolder).padding(.bottom,18)
                }
            } else {
                HStack {
                    Place(url:m.inputs[0],name:m.inputs.count>1 ? m.ui.format("已选 %lld 项",m.inputs.count):nil)
                    Toggle("递归子目录",isOn:Binding(get:{m.deep},set:{m.deep=$0;m.scan()}))
                    Button { m.scan() } label:{Image(systemName:"arrow.clockwise")}.help("刷新").accessibilityLabel("刷新")
                    Button {showReport = true} label:{Label("扫描报告",systemImage:"chart.bar")}.sheet(isPresented:$showReport){ScanSummary(m:m).environment(\.locale,m.prefs.locale)}
                    Button("更改…"){choose()}
                }.padding(14).card()
                results
            }
        }.filesDrop { urls in
            if m.compare { m.pair[0] = urls.first; m.pair[1] = urls.dropFirst().first }
            else { m.scan(urls) }
        }.sheet(isPresented:$scopeSheet) {
            ScopeEditor(m:m).environment(\.locale,m.prefs.locale)
        }
    }
    func copy(_ paths:[String]) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(paths.joined(separator:"\n"),forType:.string)
    }
    func choose(){pick {m.scan($0)}}
    var comparison:some View {
        VStack(spacing:20) {
            ForEach(0..<2,id:\.self){ i in
                HStack {
                    Text(i == 0 ? "A":"B").font(.title.bold()).foregroundColor(.blue)
                    if let u = m.pair[i] { Place(url:u) } else { Text("拖入一个文件"); Spacer() }
                    if m.pair[i] != nil {
                        Button {m.pair[i] = nil} label:{Image(systemName:"xmark.circle.fill")}
                            .buttonStyle(.plain).help("清除文件").accessibilityLabel("清除文件")
                    }
                    Button("选择文件…"){ pick(true,many:false,dirs:false){ m.pair[i] = $0.first } }
                }.padding(22).card().filesDrop{ urls in
                    if urls.count == 2 {m.pair = urls.map(Optional.some)}
                    else {m.pair[i] = urls.first}
                }
            }
            HStack {
                Button {m.pair.swapAt(0,1)} label:{Label("交换文件",systemImage:"arrow.up.arrow.down")}
                Button("清空比对"){m.pair = [nil,nil]}
            }.disabled(m.pair.allSatisfy{$0 == nil})
            if let a = m.pair[0], let b = m.pair[1] {
                if let x = fact(a),let y = fact(b),x.file,y.file {
                    let linked = a.path != b.path && x.confirmedLink(y)
                    Text(LocalizedStringKey(a.path == b.path ? "选择了同一路径" : x.cloud || y.cloud ? "云端占位项目，暂不核验" : linked ? "两条路径指向同一文件" : x.key == y.key ? "文件身份或链接数异常" : "文件身份不同")).font(.title2).foregroundColor(linked ? .good:.attention)
                    Text("A  \(x.key.dev) / \(x.key.inode)      B  \(y.key.dev) / \(y.key.inode)").monospaced()
                } else {Text("无法比对，请选择两个可访问的普通文件")}
            }
            Spacer()
        }
    }
    @ViewBuilder var results:some View {
        let rows = m.visible
        let selected = m.results.selection(m.selection)
        let stats = m.report.stats
        Stats(values:[stats.total,stats.multi,stats.single,stats.incomplete],names:["文件总数","多链接","单链接","未完全定位"],icons:["doc","link","doc","magnifyingglass"])
        HStack {
            Picker("搜索筛选",selection:$m.filter) {
                Text("全部").tag(0); Text("多链接").tag(1); Text("单链接").tag(2); Text("未完全定位").tag(3); Text("警告").tag(4)
            }.pickerStyle(.segmented).labelsHidden().frame(maxWidth:390)
            Spacer()
            SearchBox(prompt:"搜索文件名或路径",term:$m.search,focus:$focus).frame(maxWidth:200)
            if m.filtering {ProgressView().controlSize(.small)}
            Button {m.export()} label:{Label("导出 CSV",systemImage:"square.and.arrow.up")}.disabled(rows.isEmpty || m.filtering)
        }.padding(.bottom,12).onReceive(m.focusSearch){page in if page == 0 {focus = true}}
        Table(rows,selection:$m.selection,sortOrder:$m.order) {
            TableColumn("文件名",value:\.name){ h in Label(h.name,systemImage:"doc").lineLimit(1).help(h.id) }
            TableColumn("大小",value:\.size){ h in Text(h.count == 0 ? "—":h.size.formatted(.byteCount(style:.file).locale(m.prefs.locale))) }.width(95)
            TableColumn("链接数",value:\.count){ h in Text(String(h.count)) }.width(62)
            TableColumn("已定位",value:\.located){ h in Text(h.count == 0 ? "—":"\(h.paths.count) / \(h.count)") }.width(78)
            TableColumn("状态",value:\.state){ h in Text("●  "+m.ui.message(h.state)).foregroundColor(h.count>h.paths.count || !h.warning.isEmpty ? .attention : h.count==1 ? .secondary:.good).help(m.ui.message(h.state)) }.width(130)
        }.environment(\.defaultMinListRowHeight,34).tableStyle(.inset(alternatesRowBackgrounds:false)).clipShape(RoundedRectangle(cornerRadius:12)).frame(minHeight:110)
        .contextMenu(forSelectionType:String.self){ ids in
            let items = m.results.selection(ids)
            if !items.isEmpty {
                Button {NSWorkspace.shared.activateFileViewerSelecting(items.map{$0.paths[0]})} label:{Label(m.ui("在 Finder 中显示"),systemImage:"folder")}
                Button {copy(items.map{$0.id})} label:{Label(m.ui("复制所选路径"),systemImage:"doc.on.doc")}
                Button {copy(items.flatMap{$0.paths.map(\.path)})} label:{Label(m.ui("复制所有关联路径"),systemImage:"link")}
                Button("加入复制"){m.carryCopies(items.compactMap{$0.warning.isEmpty ? $0.paths.first:nil})}
                if items.contains(where:{$0.count==1 && $0.warning.isEmpty}) {
                    Button {m.carry(ids)} label:{Label(m.ui("单链接带入创建"),systemImage:"plus.circle")}
                }
            }
        }
        .overlay {
            if rows.isEmpty && !m.filtering {
                if m.running {ProgressView().controlSize(.small)}
                else {Text("没有匹配项").foregroundStyle(.secondary)}
            }
        }
        if let h = selected.first {
            HStack { Text(LocalizedStringKey(h.count>0 ? "已确认路径":"未读取路径")).bold(); Text(h.count == 0 ? m.ui.message(h.warning) : "\(h.located) / \(h.count)").foregroundStyle(.secondary).lineLimit(1); Spacer(); if selected.count>1 {Text("\(selected.count) 项").foregroundStyle(.secondary)} }.padding(.top,12)
            ScrollView { LazyVStack(spacing:9) { ForEach(h.paths,id:\.path){ u in PathRow(url:u,label:u == h.paths.first ? "查询路径":"关联路径").contextMenu { Button("加入复制"){m.carryCopies([u])} } } } }.frame(height:74)
        }
        Divider()
        HStack {
            if m.partial { Text("部分结果").foregroundColor(.attention) }
            Text("\(rows.count) 项").foregroundStyle(.secondary)
            Button {m.filter = 4; m.search = ""} label:{Label(String(stats.warnings),systemImage:"exclamationmark.triangle")}.buttonStyle(.plain).help("警告").accessibilityLabel("警告").disabled(stats.warnings == 0)
            Text(String(format:"%.2f s",m.report.seconds)).foregroundStyle(.secondary).monospacedDigit()
            Spacer()
            if selected.contains(where:{$0.count==1 && $0.warning.isEmpty}) { Button("单链接带入创建"){m.carry()} }
            Button("扩大查询范围 (\(m.allScopes.count))"){scopeSheet = true}.buttonStyle(.borderedProminent)
        }.padding(.vertical,15)
    }
}

private struct ScopeEditor:View {
    @ObservedObject var m:Model
    @Environment(\.dismiss) private var dismiss
    @State private var draft:[URL]

    init(m:Model) {
        self.m = m
        _draft = State(initialValue:m.scopes)
    }
    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            Text("额外扫描目录").font(.title2)
            Text("此处添加的目录仅本次有效。常用范围请在设置中管理。").foregroundStyle(.secondary)
            ScrollView {
                LazyVStack(alignment:.leading,spacing:12) {
                    ForEach(m.prefs.folders,id:\.self) { path in
                        Label(path,systemImage:"lock").lineLimit(1).truncationMode(.middle).help(path).foregroundStyle(.secondary)
                    }
                    ForEach(draft,id:\.path) { url in
                        HStack {
                            Text(url.path).lineLimit(1).truncationMode(.middle).help(url.path)
                            Spacer()
                            Button("移除"){draft.removeAll{$0.path == url.path}}
                                .buttonStyle(.bordered).accessibilityValue(url.lastPathComponent)
                        }
                    }
                }.padding(12)
            }.card()
            HStack {
                Button("添加目录…") {
                    pick(false){ urls in
                        for u in urls where !draft.contains(where:{$0.path == u.path}) && !m.prefs.folders.contains(u.path) {
                            draft.append(u)
                        }
                    }
                }
                Spacer()
                Button("取消"){dismiss()}.keyboardShortcut(.cancelAction)
                Button("完成并刷新"){m.scopes = draft; dismiss(); m.scan()}.keyboardShortcut(.defaultAction)
                    .disabled(m.running)
            }
        }.padding(22).frame(width:540,height:340)
    }
}

struct ScanSummary:View {
    @ObservedObject var m:Model
    @Environment(\.dismiss) var dismiss
    var body:some View {
        let stats = m.report.stats
        VStack(alignment:.leading,spacing:12) {
            HStack {
                Label("扫描报告",systemImage:"chart.bar").font(.title2.bold())
                Spacer()
                if m.partial {Text("部分结果").foregroundColor(.attention)}
                Text(m.time.formatted(.dateTime.year().month().day().hour().minute().locale(m.prefs.locale))).foregroundStyle(.secondary)
            }
            Stats(values:[stats.total,stats.multi,stats.single,stats.incomplete],
                  names:["文件总数","多链接","单链接","未完全定位"],icons:["doc","link","doc","magnifyingglass"])
            Grid(alignment:.leading,horizontalSpacing:20,verticalSpacing:12) {
                metric("遍历目录",String(m.report.folders))
                metric("检查条目",String(m.report.examined))
                metric("已确认路径",String(stats.paths))
                metric("尚未定位的路径",String(stats.missing))
                metric("警告",String(stats.warnings))
                metric("去重后逻辑大小",stats.bytes.formatted(.byteCount(style:.file).locale(m.prefs.locale)))
                metric("扫描耗时",String(format:"%.3f s",m.report.seconds))
            }.padding(16).card()
            Text("按文件身份去重，统计全部查询结果，不受列表筛选影响。逻辑大小不等于释放的空间。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
            Text(m.scopeText).lineLimit(2).truncationMode(.middle).help(m.scopeText).textSelection(.enabled)
            HStack {
                Button("未完全定位"){m.search="";m.filter=3;dismiss()}.disabled(stats.incomplete==0)
                Button("警告"){m.search="";m.filter=4;dismiss()}.disabled(stats.warnings==0)
                Spacer()
                Button("完成"){dismiss()}.keyboardShortcut(.defaultAction)
            }
        }.padding(24).frame(width:600).background(Color(nsColor:.windowBackgroundColor))
    }
    func metric(_ label:LocalizedStringKey,_ value:String) -> some View {
        GridRow {
            Text(label).foregroundStyle(.secondary)
            Text(value).monospacedDigit().frame(maxWidth:.infinity,alignment:.trailing)
        }
    }
}
