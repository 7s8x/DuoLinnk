import SwiftUI

struct CopyTabs:View {
    @ObservedObject var m:Model
    var body:some View {
        Picker("复制视图",selection:$m.copies.showingTransfers) {
            Text("新建复制").tag(false)
            Text(m.ui("进行中") + (m.copies.count > 0 ? "  \(m.copies.count)" : "")).tag(true)
        }.labelsHidden().pickerStyle(.segmented).frame(width:245)
    }
}

struct CopyMini:View {
    @ObservedObject var m:Model
    var body:some View {
        Button {
            m.page = 3
            m.copies.showingTransfers = true
        } label:{
            VStack(spacing:9) {
                HStack { Text(m.ui(m.copies.paused ? "已暂停":"正在复制")); Spacer(); Text(m.copies.fraction,format:.percent.precision(.fractionLength(0))).foregroundColor(.blue) }.bold()
                ProgressView(value:m.copies.fraction)
                HStack {Text(m.copies.paused ? "—":m.copies.speed); Spacer(); Text(m.copies.paused ? "—":m.copies.remaining)}.font(.caption.monospacedDigit()).foregroundStyle(.secondary)
            }.font(.callout).padding(13).card()
        }.buttonStyle(.plain).padding(.bottom,9)
    }
}

struct CopyPage:View {
    @ObservedObject var m:Model
    @State private var options = false
    @State private var advanced = false
    @State private var onlyIssues = false
    @State private var showSources = false
    @State private var allItems = false
    @State private var confirming:CopyPlan?
    @State private var trustTool = false
    private var c:CopyWorkspace {m.copies}
    var body:some View {
        Group {
            if c.showingTransfers { transfers }
            else { draft }
        }.frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.top)
        .sheet(item:$confirming) { plan in
            VStack(alignment:.leading,spacing:14) {
                Text("确认备份并替换").font(.title2.bold())
                Text("逐项校验新副本，将原文件保留为同目录的 .backup 文件。其他硬链接仍指向原文件。")
                List(plan.replacements,id:\.entry.dst.path) { item in
                    VStack(alignment:.leading) {
                        Text(item.entry.dst.path).textSelection(.enabled)
                        if let conflict = item.conflict {comparison(item,conflict)}
                    }
                }
                HStack {
                    Spacer()
                    Button("取消"){confirming = nil}.keyboardShortcut(.cancelAction)
                    Button(m.ui.format("确认替换 %lld 项",plan.replacements.count)) {
                        confirming = nil
                        m.enqueueCopy(confirmed:plan.id)
                    }.buttonStyle(.borderedProminent)
                }
            }.padding(20).frame(width:620,height:380)
        }
        .sheet(isPresented:$advanced) {
            VStack(alignment:.leading,spacing:16) {
                HStack {
                    Text("高级选项").font(.title2.bold())
                    Spacer()
                    Text("仅本次复制").foregroundStyle(.secondary)
                }
                controls
                if let p = c.preview {
                    Text(m.ui("预计写入")+" · "+(p.clones == 0 ? bytes(p.writes) : p.writes == 0 ? m.ui("按需分配") : bytes(p.writes)+" +"))
                    Text(m.ui(p.reason)).foregroundStyle(.secondary)
                    if let tool = p.rsync {Text(tool.path+" · "+tool.version).font(.caption)}
                } else if !c.problem.isEmpty {Text(m.ui.message(c.problem)).foregroundColor(.attention)}
                HStack {
                    Button("恢复自动设置"){m.copies.resetOptions(); m.preflightCopy()}.disabled(c.automatic)
                    Spacer()
                    Button("好"){advanced = false}.keyboardShortcut(.defaultAction)
                }
            }.padding(20).frame(width:710)
            .alert("仅选择可信的 rsync 程序",isPresented:$trustTool) {
                Button("取消",role:.cancel){}
                Button("选择程序") {
                    pick(true,many:false,dirs:false) { urls in
                        if let url = urls.first {selectTool(url.path)}
                    }
                }
            } message:{Text("预检会执行所选程序读取版本。该程序可访问当前用户的文件。")}
        }
        .sheet(isPresented:$showSources) {
            VStack {
                Text("来源").font(.title2.bold())
                List(c.sources,id:\.self) { source in
                    HStack {
                        Place(url:source.url)
                        Button("移除来源"){m.copies.sources.removeAll{$0 == source}; m.preflightCopy()}
                    }
                }
                Button("好"){showSources = false}.keyboardShortcut(.defaultAction)
            }.padding().frame(width:620,height:400)
        }
        .sheet(isPresented:$allItems) {
            VStack {
                HStack {
                    Text("复制预览").font(.title2.bold()); Spacer()
                    Toggle("跳过与冲突",isOn:$onlyIssues)
                    Button("好"){allItems = false}.keyboardShortcut(.defaultAction)
                }
                Text("默认跳过同名文件。勾选替换后，开始复制前还需确认。").foregroundStyle(.secondary)
                if let p = c.preview { rows(p,issues:onlyIssues,expanded:true) }
            }.padding().frame(width:730,height:480)
        }
    }
    private func add(_ urls:[URL]) {m.addCopies(urls.map{Source(url:$0)})}
    private var locations:some View {
        VStack(spacing:0) {
            HStack(spacing:12) {
                Text("来源").bold().frame(width:80,alignment:.leading)
                if let s = c.sources.first {
                    Place(url:s.url)
                    Button(m.ui("来源") + " (\(c.sources.count))"){showSources = true}
                } else {Label("拖入文件或文件夹",systemImage:"folder").foregroundStyle(.secondary); Spacer()}
                Button {pick {add($0)}} label:{Label("添加来源",systemImage:"plus")}
            }.padding(.horizontal,16).frame(height:68).contentShape(Rectangle()).filesDrop(add)
            Divider()
            HStack(spacing:12) {
                Text("目标目录").bold().frame(width:80,alignment:.leading)
                if let d = c.destination {Place(url:d)}
                else {Label("拖入目标父目录",systemImage:"folder").foregroundStyle(.secondary); Spacer()}
                Button("选择目录…"){pick(false,many:false){m.copies.destination = $0.first; m.preflightCopy()}}
            }.padding(.horizontal,16).frame(height:68).contentShape(Rectangle()).filesDrop {
                guard $0.count == 1 else {m.error = "请选择一个目标文件夹。";return}
                m.copies.destination = $0.first
                m.preflightCopy()
            }
        }.card()
    }
    private var supportsResume:Bool {
        c.options.rsyncPath == nil && (c.preview?.hasStreams ?? true)
    }
    private func selectTool(_ path:String?) {
        m.copies.options.rsyncPath = path
        m.preflightCopy()
    }
    private var scope:some View {
        HStack(spacing:14) {
            Picker("复制范围",selection:Binding(get:{c.options.incremental},set:{
                m.copies.options.incremental = $0
                m.preflightCopy()
            })) {
                Text("全部文件").tag(false)
                Text("增量复制").tag(true)
            }.pickerStyle(.segmented).labelsHidden().frame(width:205)
            Toggle("严格比对",isOn:Binding(get:{c.options.incremental && c.options.strict},set:{
                m.copies.options.strict = $0
                m.preflightCopy()
            })).disabled(!c.options.incremental).help("预检时读取同名文件，按 SHA-256 比较内容。")
            Spacer()
            Menu {
                Button("自动选择"){selectTool(nil)}
                ForEach(RsyncTool.available,id:\.self) { path in Button(path){selectTool(path)} }
                Divider()
                Button("选择其他 rsync…"){trustTool = true}
            } label: {
                Text(c.options.rsyncPath == nil ? m.ui("自动选择") : "rsync")
            }.fixedSize().disabled(c.mode != .smart)
            .help(c.options.rsyncPath ?? m.ui("智能复制可选 rsync"))
        }
    }
    private func comparison(_ item:CopyItem,_ conflict:CopyConflict) -> some View {
        func details(_ stamp:CopyStamp) -> String {
            bytes(stamp.bytes)+" · "+Date(timeIntervalSince1970:Double(stamp.seconds)).formatted()
        }
        return VStack(alignment:.leading,spacing:3) {
            if let source = item.stamp {Text(m.ui("来源")+" "+details(source)+" · "+m.ui(conflict.classification))}
            Text(m.ui("目标")+" "+details(conflict.target)+" · "+m.ui.format("链接数 %lld",conflict.links))
        }.font(.caption).foregroundStyle(.secondary)
    }
    private func choose(_ item:CopyItem,_ value:Bool) {
        guard var plan = c.preview else {return}
        var paths = Set(plan.replacements.map{$0.entry.dst.path})
        if value {paths.insert(item.entry.dst.path)} else {paths.remove(item.entry.dst.path)}
        plan.selectReplacements(paths)
        m.copies.preview = plan
    }
    private var controls:some View {
        VStack(spacing:12) {
            HStack {
                Text("复制模式").bold()
                Picker("复制模式",selection:Binding(get:{c.mode},set:{m.copies.mode = $0;if $0 != .smart {m.copies.options.rsyncPath = nil};m.preflightCopy()})) {
                    ForEach(CopyMode.allCases,id:\.self){mode in Text(m.ui(mode.rawValue)).tag(mode).disabled(mode == .clone && c.preview?.canClone == false && c.mode != .clone)}
                }.pickerStyle(.segmented).labelsHidden().frame(maxWidth:410).help("仅克隆要求所有待复制文件位于同一支持克隆的 APFS 卷。")
                Spacer()
                if c.preview?.network == true {Label("网络共享",systemImage:"network").foregroundStyle(.secondary)}
            }
            scope
            HStack(spacing:20) {
                Toggle("保留时间与权限",isOn:Binding(get:{c.attributes},set:{m.copies.attributes = $0;m.preflightCopy()}))
                    .disabled(c.mode == .clone).help("克隆沿用来源属性，普通复制保留文件时间与权限。")
                Toggle("跳过隐藏项目",isOn:Binding(get:{c.skipHidden},set:{m.copies.skipHidden = $0;m.preflightCopy()}))
                Spacer()
                Button {options.toggle()} label:{Label("复制说明",systemImage:"info.circle")}.buttonStyle(.link)
                    .popover(isPresented:$options) {
                        Text("分块读写可续传，克隆及系统复制按文件重试。SHA-256 校验在写入完成后比对来源与副本。取消保留已确认进度，可从历史预览补传。")
                            .padding().frame(width:320).fixedSize(horizontal:false,vertical:true)
                    }
            }.toggleStyle(.checkbox)
            HStack(spacing:16) {
                Toggle("断点续传",isOn:Binding(get:{c.resume && m.prefs.record && c.mode != .clone && supportsResume},set:{m.copies.resume = $0}))
                    .disabled(!m.prefs.record || c.mode == .clone || !supportsResume)
                    .help("分块读写每 8 MiB 保存进度，需要开启历史记录。")
                Toggle("失败自动重试",isOn:$m.copies.retry).help("仅临时错误，最多重试两次。")
                Toggle("SHA-256 校验",isOn:Binding(get:{c.verify || c.options.rsyncPath != nil},set:{m.copies.verify = $0})).disabled(c.options.rsyncPath != nil)
                Spacer()
                Text(m.prefs.record ? LocalizedStringKey("记录复制历史"):LocalizedStringKey("仅本次会话")).font(.caption).foregroundStyle(.secondary)
            }.toggleStyle(.checkbox)
        }.padding(13).card()
    }
    private var draft:some View {
        VStack(alignment:.leading,spacing:12) {
            locations
            HStack(spacing:10) {
                Image(systemName:c.automatic ? "wand.and.stars":"slider.horizontal.3").foregroundColor(.accentColor)
                if c.automatic {Text("自动选择复制方式，同名文件默认跳过。")}
                else {Text(m.ui("自定义复制")+" · "+m.ui(c.mode.rawValue)+(c.options.rsyncPath == nil ? "" : " · rsync"))}
                Spacer()
                Button("高级选项"){advanced = true}.buttonStyle(.link)
            }.padding(12).background(Color.blue.opacity(0.075),in:RoundedRectangle(cornerRadius:10))
            if let p = c.preview {
                if !p.ready || p.count == 0 {
                    Text(m.ui(p.reason)).font(.callout).foregroundColor(p.blocked == nil ? .secondary:.attention)
                }
                HStack {
                    Text("复制预览").font(.headline); Spacer()
                    if p.items.contains(where:{$0.conflict?.method != nil}) {
                        Button("处理冲突"){onlyIssues = true; allItems = true}.buttonStyle(.link)
                    }
                    Button("查看全部"){onlyIssues = false; allItems = true}.buttonStyle(.link)
                }
                VStack(spacing:0) {
                    HStack {
                        metric("doc","待复制",String(p.count),.blue)
                        metric("cube","文件总大小",bytes(p.size),.purple)
                        metric("forward.end","已跳过",String(p.skipped),.secondary)
                        metric("externaldrive","目标可用",p.free.map(bytes) ?? "—",.blue)
                    }.padding(.vertical,12)
                    Divider()
                    rows(p)
                }.card()
            } else {
                Spacer()
                HStack {
                    Spacer()
                    if c.planning { ProgressView().controlSize(.small); Text("正在检查文件…") }
                    else if !c.problem.isEmpty {Text(m.ui.message(c.problem)).foregroundColor(.attention).textSelection(.enabled)}
                    else {Label("选择来源和目标后自动检查文件",systemImage:"doc.on.doc").foregroundStyle(.secondary)}
                    Spacer()
                }
                Spacer()
            }
            HStack {
                if let p = c.preview,!p.replacements.isEmpty {
                    Text(m.ui.format("将备份并替换 %lld 项",p.replacements.count)).foregroundColor(.attention)
                }
                Spacer()
                Button("重新检查"){m.preflightCopy()}.disabled(c.sources.isEmpty || c.destination == nil)
                Button(m.ui(c.active == nil ? "开始复制":"加入复制队列")){
                    if let p = c.preview,!p.replacements.isEmpty {confirming = p} else {m.enqueueCopy()}
                }
                    .buttonStyle(.borderedProminent).disabled(c.preview?.ready != true)
            }.padding(.bottom,16)
        }
    }
    private func metric(_ icon:String,_ key:String,_ value:String,_ color:Color) -> some View {
        HStack {
            Image(systemName:icon).foregroundColor(color).frame(width:32,height:32).background(color.opacity(0.11),in:Circle())
            VStack(alignment:.leading) {
                Text(value).font(.title3.bold()).lineLimit(1).minimumScaleFactor(0.72)
                Text(m.ui(key)).font(.caption).foregroundStyle(.secondary)
            }
        }.frame(maxWidth:.infinity)
    }
    private func rows(_ p:CopyPlan,issues:Bool = false,expanded:Bool = false) -> some View {
        VStack(spacing:0) {
            HStack {
                Text("文件名");Spacer()
                Text("大小").frame(width:90)
                if expanded {Text("复制方式").frame(width:114)}
                Text("检查结果").frame(width:158)
            }.foregroundStyle(.secondary).padding(.horizontal,14).frame(height:29)
            Divider()
            ScrollView {
                LazyVStack(spacing:0) {
                    ForEach(p.items.indices,id:\.self) { index in
                        let item = p.items[index]
                        if !issues || item.skipped || item.conflict != nil {
                            HStack {
                                Image(systemName:item.entry.dir ? "folder.fill":"doc").foregroundColor(.blue)
                                Text(String(item.entry.dst.path.dropFirst(p.dest.path.count))).lineLimit(1).truncationMode(.middle)
                                Spacer()
                                Text(item.stamp.map{bytes($0.bytes)} ?? "—").frame(width:90)
                                if expanded {Text(item.method.map{m.ui($0.rawValue)} ?? "—").frame(width:114)}
                                Text(m.ui.message(item.status)).lineLimit(1).foregroundColor(item.skipped ? (["疑似相同","内容相同","同一文件，已跳过"].contains(item.status) ? .secondary:.attention):.good).frame(width:158)
                            }.padding(.horizontal,14).frame(height:33).help(item.entry.src.path+" → "+item.entry.dst.path+" · "+m.ui.message(item.status))
                            if expanded,let conflict = item.conflict {
                                HStack {
                                    comparison(item,conflict)
                                    Spacer()
                                    if conflict.method != nil {
                                        Toggle("备份后替换",isOn:Binding(get:{conflict.replace},set:{choose(item,$0)}))
                                    }
                                }.padding(.horizontal,14).padding(.bottom,8)
                            }
                        }
                    }
                }
            }.frame(minHeight:68)
        }
    }
    private var transfers:some View {
        VStack(spacing:12) {
            ScrollView {
                LazyVStack(alignment:.leading,spacing:14) {
                    if let p = c.active {activeCard(p)}
                    if !c.queue.isEmpty {
                        Text(m.ui("等待中")+"  \(c.queue.count)").font(.headline)
                        ForEach(c.queue) { p in
                            HStack {
                                Place(url:p.sources[0].url,name:p.title)
                                Text(bytes(p.size))
                                Button("取消"){m.copies.queue.removeAll{$0.id == p.id}}
                            }.padding().card()
                        }
                    }
                    if !c.completed.isEmpty {
                        Text("本次结果").font(.headline)
                        ForEach(c.completed){ result in
                            VStack(alignment:.leading,spacing:8) {
                                HStack {
                                    Text(result.title).bold().lineLimit(1).truncationMode(.middle)
                                    Spacer()
                                    Text(m.ui(result.status)).foregroundColor(["复制完成","补传完成"].contains(result.status) ? .good:.attention)
                                }
                                Text(m.ui.format("文件 %lld · 新建目录 %lld · 跳过 %lld · 失败 %lld",result.progress.finished,result.progress.directories,result.skipped,result.progress.failed)).foregroundStyle(.secondary)
                                Text(m.ui.format("已校验 %lld · 自动重试 %lld",result.progress.verified,result.progress.retries)).font(.caption).foregroundStyle(.secondary)
                                if !result.fallback.isEmpty {
                                    Button("改用物理复制并重新预检") {
                                        m.copies.attributes = result.attributes
                                        m.copies.skipHidden = result.skipHidden
                                        m.copies.destination = result.dest
                                        m.copies.mode = .physical
                                        m.copies.options.rsyncPath = nil
                                        m.addCopies(result.fallback)
                                    }.disabled(!c.sources.isEmpty)
                                }
                                if result.progress.remaining > 0 {
                                    Text(m.ui.format("仍有 %lld 项待处理，请重新核验。",result.progress.remaining))
                                }
                                if !result.progress.backups.isEmpty {
                                    Text(m.ui("请保留备份路径，未记录的对应关系将在退出后丢失。")).font(.caption)
                                    DisclosureGroup("原文件备份"){Text(zip(result.progress.backupTargets,result.progress.backups).map { $0 + " → " + $1 }.joined(separator:"\n")).textSelection(.enabled)}
                                }
                                if !result.progress.notes.isEmpty {
                                    DisclosureGroup("错误详情（前 100 项）"){Text(result.progress.notes.joined(separator:"\n")).textSelection(.enabled)}
                                }
                            }.padding().card()
                        }
                    }
                    if c.active == nil && c.completed.isEmpty {
                        Label("暂无复制任务",systemImage:"doc.on.doc").foregroundStyle(.secondary).padding(.top,90).frame(maxWidth:.infinity)
                    }
                }.padding(2)
            }
            HStack {
                Button("查看复制历史") {m.showCopies = true; m.page = 2}.buttonStyle(.link)
                Spacer()
                Button {m.copies.showingTransfers = false} label:{Label("新建复制",systemImage:"plus")}.buttonStyle(.borderedProminent)
            }.padding(.bottom,16)
        }
    }
    @ViewBuilder private func activeCard(_ p:CopyPlan) -> some View {
        Text(m.ui(c.paused ? "已暂停":"正在复制")).font(.headline)
        VStack(alignment:.leading,spacing:14) {
            HStack {
                Place(url:p.dest,name:p.title)
                Button(m.ui(c.paused ? "继续复制":"暂停")){m.pauseCopy()}.disabled(c.cancelling)
                Button(m.ui(c.cancelling ? "正在取消…":"取消")){m.cancelCopy()}.disabled(c.cancelling)
            }
            HStack {
                if c.progress.checking {ProgressView().controlSize(.small); Text("正在校验…").foregroundColor(.blue)}
                Label(c.progress.file,systemImage:"doc").lineLimit(1).truncationMode(.middle)
                Spacer()
                Text(c.fraction,format:.percent.precision(.fractionLength(0))).font(.title.bold()).foregroundColor(.blue)
            }
            ProgressView(value:c.fraction)
            HStack {
                Text(bytes(c.progress.logical)+" / "+bytes(p.size)+"   ·   \(c.progress.finished) / \(p.count)")
                Spacer()
                if p.writes > 0 && !c.paused && !c.progress.checking { Text(m.ui("预计剩余")+" "+c.remaining) }
            }.foregroundStyle(.secondary).monospacedDigit()
            Text(m.ui.format("已校验 %lld · 自动重试 %lld",c.progress.verified,c.progress.retries)).foregroundStyle(.secondary)
            if p.clones == p.count {
                Text(m.ui(p.reason)).foregroundStyle(.secondary)
            } else {
                speedChart
            }
        }.padding(20).card()
    }
    @ViewBuilder private var speedChart:some View {
        Divider()
        HStack {
            Text("传输速度").bold()
            Text(c.paused ? "—" : c.speed).foregroundColor(.blue)
            Spacer()
            Text(m.ui(c.progress.method)).foregroundStyle(.secondary)
        }
        if !c.rates.isEmpty {
            ZStack {
                RateGraph(samples:c.rates,filled:true).fill(Color.blue.opacity(0.12))
                RateGraph(samples:c.rates,filled:false).stroke(Color.blue,lineWidth:2)
            }.frame(height:95).background(Color.blue.opacity(0.05),in:RoundedRectangle(cornerRadius:8))
        }
    }
}

// Simple vector paths also work on Intel hosts without a usable Metal device.
private struct RateGraph:Shape {
    let samples:[Double]
    let filled:Bool

    func path(in rect:CGRect) -> Path {
        var line = Path()
        guard !samples.isEmpty else {return line}
        let peak = max(1,samples.max() ?? 0)
        for (index,value) in samples.enumerated() {
            let point = CGPoint(x:rect.minX + rect.width*Double(index+1)/60,
                                y:rect.minY + rect.height*(1-0.9*value/peak))
            if index == 0 {line.move(to:CGPoint(x:rect.minX,y:point.y))}
            line.addLine(to:point)
        }
        if filled {
            line.addLine(to:CGPoint(x:rect.minX + rect.width*Double(samples.count)/60,y:rect.maxY))
            line.addLine(to:CGPoint(x:rect.minX,y:rect.maxY))
            line.closeSubpath()
        }
        return line
    }
}
