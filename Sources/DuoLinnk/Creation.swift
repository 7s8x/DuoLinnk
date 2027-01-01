import SwiftUI

struct LinkTabs:View {
    @ObservedObject var m:Model
    var body:some View {
        Picker("硬链接视图",selection:$m.links.showing) {
            Text("新建硬链接").tag(false)
            Text(m.ui("进行中") + (m.links.count > 0 ? "  \(m.links.count)" : "")).tag(true)
        }.labelsHidden().pickerStyle(.segmented).frame(width:244)
    }
}

struct RevealLink:View {
    let url:URL
    var body:some View {
        Button { NSWorkspace.shared.activateFileViewerSelecting([url]) } label:{Image(systemName:"folder")}
            .buttonStyle(.plain).foregroundColor(.blue).help("在 Finder 中显示").accessibilityLabel("在 Finder 中显示")
    }
}

struct LinkMetric:View {
    let icon:String, value:String, title:String, color:Color
    init(_ icon:String,_ value:String,_ title:String,_ color:Color) {
        self.icon = icon; self.value = value; self.title = title; self.color = color
    }
    var body:some View {
        HStack(spacing:9) {
            Image(systemName:icon).font(.title3).foregroundColor(color).frame(width:33,height:33)
                .background(color.opacity(0.1),in:Circle())
            VStack(alignment:.leading,spacing:2) {
                Text(value).font(.title3.bold()).monospacedDigit()
                Text(LocalizedStringKey(title)).font(.caption).foregroundStyle(.secondary)
            }.lineLimit(1).minimumScaleFactor(0.78)
        }.frame(maxWidth:.infinity,alignment:.leading).padding(.leading,12)
    }
}

struct Creation:View {
    @ObservedObject var m:Model
    @State private var advanced = false
    @State private var manage = false
    var body:some View {
        Group {
            if m.links.showing {LinkTransfers(m:m)}
            else {
                VStack(spacing:12) {
                    locations
                    HStack {
                        if let storage = m.linkStorage, m.plan != nil {
                            Label(m.ui("同一存储卷")+" ("+storage.format+")",systemImage:"checkmark.circle")
                            if storage.hardLinks == true {
                                Label("支持硬链接",systemImage:"checkmark.circle")
                            } else {Label("硬链接支持待确认",systemImage:"questionmark.circle").foregroundColor(.attention)}
                            Label("目标可写",systemImage:"checkmark.circle")
                        }
                        Spacer()
                        Button { advanced.toggle() } label:{ Label("高级选项",systemImage:"slider.horizontal.3").foregroundColor(.blue) }
                            .buttonStyle(.link).popover(isPresented:$advanced) { options }
                    }.foregroundColor(.good).font(.callout)
                    if let plan = m.plan {
                        LinkPreview(m:m,job:plan).id(plan.id)
                    } else {
                        Spacer()
                        Empty(symbol:"link",title:"创建预览",caption:"选择来源和目标后自动预检")
                        Spacer()
                        HStack {
                            Button("清空选择"){m.resetLinks()}.disabled(m.sources.isEmpty && m.dest == nil)
                            Spacer()
                            Button("重新预检"){m.preview()}.disabled(m.dest == nil || m.sources.isEmpty)
                        }
                    }
                }.padding(.bottom,16)
            }
        }.frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.top)
    }
    private var locations:some View {
        VStack(spacing:0) {
            HStack(spacing:14) {
                Text("来源").bold().frame(width:82,alignment:.leading)
                if let first = m.sources.first {
                    Place(url:first.url)
                    if m.sources.count > 1 {
                        Button(m.ui.format("共 %lld 项",m.sources.count)){manage = true}
                    }
                    RevealLink(url:first.url)
                    Button { m.sources.removeFirst(); m.preview() } label:{Image(systemName:"xmark")}.buttonStyle(.plain).help("移除来源")
                } else {Text("拖入文件或文件夹，或点击添加").foregroundStyle(.secondary); Spacer()}
                Button {pick {m.add($0)}} label:{Label("添加来源",systemImage:"plus")}
            }.padding(.horizontal,16).frame(height:65).contentShape(Rectangle()).filesDrop{m.add($0)}
            Divider()
            HStack(spacing:14) {
                Text("目标目录").bold().frame(width:82,alignment:.leading)
                if let d = m.dest {Place(url:d); RevealLink(url:d)}
                else { Text("拖入目标父目录").foregroundStyle(.secondary); Spacer() }
                Button("选择目录…"){pick(false,many:false){m.dest = $0.first; m.preview()}}
            }.padding(.horizontal,16).frame(height:65).contentShape(Rectangle()).filesDrop{urls in
                guard urls.count == 1, fact(urls[0])?.dir == true else {m.error = "请选择已下载且可写的目标文件夹"; return}
                m.dest = urls[0]; m.preview()
            }
        }.card().sheet(isPresented:$manage) {
            VStack {
                List(m.sources,id:\.self) { item in
                    HStack {
                        Place(url:item.url)
                        Button {m.sources.removeAll{$0 == item}} label:{Image(systemName:"xmark")}
                    }
                }
                Button("完成"){manage = false}.keyboardShortcut(.defaultAction)
            }.frame(width:540,height:360).padding()
        }.observeValue(manage){open in if !open {m.preview()}}
    }
    private var options:some View {
        VStack(alignment:.leading,spacing:13) {
            Text("仅本次任务").bold()
            Toggle("跳过目录中的隐藏文件及文件夹",isOn:Binding(get:{m.linkHidden ?? m.prefs.skipHidden},set:{m.linkHidden = $0; m.preview()}))
            Toggle("遇到未处理冲突时禁止创建",isOn:Binding(get:{m.linkStrict ?? m.prefs.stopOnConflict},set:{m.linkStrict = $0}))
            Text("保留目录结构与空目录").foregroundStyle(.secondary)
        }.padding(18)
    }
}

struct LinkPreview:View {
    @ObservedObject var m:Model
    let job:Job
    @State private var filter = 0
    @State private var query = ""
    @State private var conflicts = false
    @State private var confirm = false
    @State private var collapsed = Set<String>()
    @State private var rows = [Int]()
    @State private var summary = LinkTotals()
    private var block:Bool {(m.linkStrict ?? m.prefs.stopOnConflict) && summary.conflicts > m.conversions.count}
    private var count:Int {summary.pending + m.conversions.count}
    private var refresh:LinkFilter {LinkFilter(index:filter,term:query,collapsed:collapsed,approved:Set(m.conversions.keys))}
    var body:some View {
        VStack(spacing:10) {
            HStack {
                Text("创建预览").font(.headline)
                Divider().frame(height:15)
                Text("最终位置").foregroundStyle(.secondary)
                if !job.sources.isEmpty {
                    let path = job.sources.count == 1 ? job.dest.appendingPathComponent(job.sources[0].prefix).appendingPathComponent(job.sources[0].url.lastPathComponent):job.dest
                    Label(path.path,systemImage:"folder").lineLimit(1).truncationMode(.middle).help(path.path)
                }
                Spacer()
                Button {m.preview()} label:{ Label("重新预检",systemImage:"arrow.clockwise") }.buttonStyle(.link)
            }
            VStack(spacing:0) {
                HStack(spacing:0) {
                    LinkMetric("doc",summary.files.formatted(),"文件总数",.blue)
                    Divider()
                    LinkMetric("plus",count.formatted(),"待创建",.purple)
                    Divider()
                    LinkMetric("link",summary.existing.formatted(),"已关联",.good)
                    Divider()
                    LinkMetric("internaldrive",bytes(summary.size),"预计避免复制",.teal)
                        .help("按待创建文件的逻辑大小估算，不代表实际释放的空间。")
                }.frame(height:42).padding(.vertical,10)
                Divider()
                HStack {
                    Picker("筛选",selection:$filter) {
                        Text("全部").tag(0); Text("待创建").tag(1); Text("已关联").tag(2)
                        Text(m.ui("异常")+" "+String(max(0,summary.issues-m.conversions.count))).tag(3)
                    }.labelsHidden().pickerStyle(.segmented).frame(width:320)
                    Spacer()
                    TextField("搜索文件名或路径",text:$query).textFieldStyle(.roundedBorder).frame(width:182)
                }.padding(.horizontal,14).padding(.vertical,9)
                Divider()
                HStack {
                    Text("文件名称"); Spacer()
                    Text("大小").frame(width:90,alignment:.leading)
                    Text("预检结果").frame(width:132,alignment:.leading)
                    Text("定位").frame(width:44)
                }.font(.caption).foregroundStyle(.secondary).padding(.horizontal,16).frame(height:27).background(Color.secondary.opacity(0.06))
                ScrollView {
                    LazyVStack(spacing:0) {
                        if rows.isEmpty {Text("没有匹配项").foregroundStyle(.secondary).padding()}
                        ForEach(rows,id:\.self) { n in row(job.entries[n]); Divider() }
                    }
                }.frame(minHeight:62)
                Divider()
                HStack {
                    Label("不覆盖已有文件。原地修改内容会影响所有关联路径。",systemImage:"info.circle")
                    Spacer()
                    Text("保留目录结构与空目录")
                }.font(.caption).foregroundStyle(.secondary).padding(10)
            }.card()
            footer
        }.task(id:refresh) {
            let current = refresh, plan = job
            let work = Task.detached(priority:.userInitiated) { current.match(plan) }
            let result = await withTaskCancellationHandler(operation:{await work.value},onCancel:{work.cancel()})
            guard !Task.isCancelled else {return}
            rows = result.0; summary = result.1
        }.sheet(isPresented:$conflicts) {LinkConflicts(m:m,job:job)}
        .sheet(isPresented:$confirm) {
            VStack(alignment:.leading,spacing:14) {
                Text("确认备份后转为硬链接").font(.title2.bold())
                Text("原目标将改名为同目录的 .backup 文件。转换后共享来源的内容和权限，修改会影响所有关联路径。")
                List(m.conversions.keys.sorted(),id:\.self){Text($0).textSelection(.enabled)}
                HStack {Spacer(); Button("取消"){confirm = false}
                    Button("确认并创建"){confirm = false; m.enqueueLinks(confirmed:job.id)}.buttonStyle(.borderedProminent)
                }
            }.padding(22).frame(width:590,height:360)
        }
    }
    private func row(_ e:Entry)->some View {
        let path = e.dst.path
        let selected = m.conversions[path] != nil
        let normal = ["待创建","已关联","目录","合并"].contains(e.result)
        let relative = String(path.dropFirst(job.dest.path.count+1))
        let tree = filter == 0 && query.isEmpty
        return HStack {
            if tree && e.dir {
                Button {if !collapsed.insert(path).inserted {collapsed.remove(path)}} label:{
                    Image(systemName:collapsed.contains(path) ? "chevron.right":"chevron.down").font(.caption)
                }.buttonStyle(.plain)
            }
            Image(systemName:e.dir ? "folder.fill":"doc").foregroundColor(.blue)
            Text(tree ? e.dst.lastPathComponent:relative).lineLimit(1).truncationMode(.middle).help(e.src.path+" → "+path)
            Spacer()
            Text(e.logicalBytes.map(bytes) ?? "—").frame(width:90,alignment:.leading)
            Text(selected ? m.ui("备份后转换"):m.ui.message(e.result)).lineLimit(1).help(m.ui.message(e.result))
                .foregroundColor(selected || e.result == "已关联" ? .good : !normal ? .attention : e.dir ? .secondary:.blue)
                .frame(width:132,alignment:.leading)
            RevealLink(url:e.src).frame(width:44)
        }.padding(.leading,tree ? CGFloat(min(6,relative.filter{$0=="/"}.count))*17:0)
         .padding(.horizontal,16).frame(height:33)
    }
    private var footer:some View {
        HStack {
            if summary.conflicts > 0 {
                Label(m.ui.format("冲突 %lld · 转换 %lld",summary.conflicts,m.conversions.count),systemImage:"exclamationmark.triangle").foregroundColor(.attention)
                Button("处理冲突"){conflicts = true}.buttonStyle(.link)
            } else if summary.issues > 0 {Button("查看异常"){filter = 3}}
            Spacer()
            Button("清空选择"){m.resetLinks()}
            Button(block ? m.ui("请先处理冲突") : count == 0 && summary.dirs > 0 ? m.ui("创建目录"):count == 1 ? m.ui("创建一个硬链接"):m.ui.format("创建 %lld 个硬链接",count)) {
                if m.conversions.isEmpty {m.enqueueLinks()} else {confirm = true}
            }.buttonStyle(.borderedProminent).controlSize(.large).disabled(block || (count == 0 && summary.dirs == 0))
        }
    }
}

struct LinkTotals {
    var files = 0, pending = 0, existing = 0, conflicts = 0, issues = 0, dirs = 0
    var size:Int64 = 0
}

struct LinkFilter:Equatable {
    let index:Int, term:String, collapsed:Set<String>, approved:Set<String>
    func match(_ job:Job)->([Int],LinkTotals) {
        var t = LinkTotals(), rows = [Int]()
        var hidden:String?
        for (i,e) in job.entries.enumerated() {
            if Task.isCancelled {break}
            if !e.dir {t.files += 1}
            if e.conflict {t.conflicts += 1}
            let path = e.dst.path
            let group:Int
            switch e.result {
            case "待创建": t.pending += 1; t.size += e.logicalBytes ?? 0; group = 1
            case "已关联": t.existing += 1; group = 2
            case "目录": t.dirs += 1; group = 0
            case "合并": group = 0
            default:t.issues += 1; group = approved.contains(path) ? 1:3
            }
            if index != 0 && group != index {continue}
            if !term.isEmpty && !path.localizedCaseInsensitiveContains(term) && !e.src.path.localizedCaseInsensitiveContains(term) {continue}
            if term.isEmpty && index == 0 {
                if let hidden, path.hasPrefix(hidden) {continue}
                hidden = collapsed.contains(path) ? path+"/":nil
            }
            rows.append(i)
        }
        return (rows,t)
    }
}
