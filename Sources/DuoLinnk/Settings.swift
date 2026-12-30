import SwiftUI
import UniformTypeIdentifiers

struct PreferencesView:View {
    @ObservedObject var m:Model
    @AppStorage("theme") private var theme = 0
    @Environment(\.accessibilityReduceTransparency) private var opaque
    @State var tab = 0
    @State private var message = ""
    @State private var review:Review?
    @State private var checking = false
    @State private var release:URL?
    private let names = ["通用","创建","查询","历史","Finder","存储兼容性","关于"]
    private let icons = ["gearshape","plus.circle","magnifyingglass","clock.arrow.circlepath","macwindow","externaldrive","info.circle"]
    var version:String { Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "1.0.0" }
    struct Review:Identifiable {
        let id = UUID()
        let importing:Bool
        let rows:[Job]
    }
    var body:some View {
        HStack(spacing:0) {
            VStack(alignment:.leading,spacing:5) {
                HStack(spacing:9) {
                    Image(nsImage:NSApp.applicationIconImage).resizable().frame(width:34,height:34)
                    Text("DuoLinnk").font(.system(size:17,weight:.semibold))
                }.padding(.leading,6).padding(.bottom,19)
                ForEach(names.indices,id:\.self) { i in
                    if i == 6 { Divider().padding(.vertical,7) }
                    Button { tab = i } label: {
                        HStack(spacing:11) {
                            Image(systemName:icons[i]).frame(width:18)
                            Text(LocalizedStringKey(names[i]))
                            Spacer()
                        }.font(.system(size:14,weight:tab == i ? .medium:.regular))
                        .padding(.horizontal,12).frame(height:36).contentShape(Rectangle())
                    }.buttonStyle(.plain)
                     .background(tab == i ? Color.accentColor.opacity(0.16):Color.clear,in:RoundedRectangle(cornerRadius:9))
                     .accessibilityAddTraits(tab == i ? .isSelected:[])
                }
                Spacer()
                Text("v"+version).font(.caption).foregroundStyle(.secondary).padding(.leading,12)
            }.padding(.horizontal,12).padding(.vertical,22).frame(width:178).background {
                if opaque {Color(nsColor:.windowBackgroundColor)} else {Rectangle().fill(.thinMaterial)}
            }
            Divider()
            VStack(spacing:0) {
                HStack {
                    Text(LocalizedStringKey(names[tab])).font(.title2.bold())
                    Spacer()
                }.padding(.horizontal,22).padding(.top,22)
                Form {
                    switch tab {
                    case 0: general
                    case 1: creation
                    case 2: query
                    case 3: history
                    case 4: finder
                    case 5: StoragePanel()
                    default: about
                    }
                }.formStyle(.grouped).disabled(m.running).id(tab)
                Divider()
                HStack {
                    Image(systemName:m.running ? "clock":"checkmark.circle")
                    Text(m.running ? LocalizedStringKey("任务结束后可修改设置") : LocalizedStringKey("更改自动保存"))
                    Spacer()
                }.font(.caption).foregroundStyle(.secondary).padding(.horizontal,22).padding(.vertical,12)
            }
        }.frame(width:760,height:520).background(Color(nsColor:.windowBackgroundColor))
        .alert("DuoLinnk",isPresented:Binding(get:{!message.isEmpty},set:{if !$0 {message=""}})){Button(m.ui("好")){message=""}} message:{Text(m.ui.message(message))}
        .sheet(item:$review) { item in
            VStack(alignment:.leading,spacing:15) {
                Text(item.importing ? LocalizedStringKey("导入历史记录"):LocalizedStringKey("移除到期记录")).font(.title2.bold())
                Text(item.importing ? LocalizedStringKey("请仅导入可信备份。已有任务会跳过，导入后请重新核验。"):LocalizedStringKey("只移除下列历史记录，不删除文件或硬链接。此操作无法撤销。"))
                List(item.rows){ j in
                    VStack(alignment:.leading) {
                        Text(j.name).bold().lineLimit(1)
                        ForEach(j.sources,id:\.self){s in Text(s.url.path).font(.caption).textSelection(.enabled)}
                        Text("→ "+j.dest.path).foregroundStyle(.secondary).textSelection(.enabled)
                    }
                }
                HStack {
                    Text("\(item.rows.count) 项");Spacer()
                    Button("取消"){review=nil}.keyboardShortcut(.cancelAction)
                    Button(role:item.importing ? nil:.destructive) { commit(item) } label: {
                        Text(item.importing ? LocalizedStringKey("确认导入"):LocalizedStringKey("确认移除"))
                    }.disabled(m.running)
                }
            }.padding(22).frame(width:570,height:420).environment(\.locale,m.prefs.locale)
        }
    }
    @ViewBuilder var general:some View {
        Section {
            Picker("外观",selection:$theme) {
                Text("跟随系统").tag(0);Text("浅色").tag(1);Text("深色").tag(2)
            }.pickerStyle(.segmented)
            Picker("语言",selection:$m.prefs.language) {
                Text("跟随系统").tag("auto");Text("简体中文").tag("zh-Hans");Text("English").tag("en")
            }
        }
        Section {
            Picker("默认启动页面",selection:$m.prefs.start) {
                ForEach(tabs.indices,id:\.self){i in Text(LocalizedStringKey(tabs[i])).tag(i)}
            }
        } footer:{Text("从 Finder 打开文件时，始终进入查询页面。")}
        Section {
            Toggle("后台任务完成时通知",isOn:Binding(get:{m.prefs.notify == true},set:{enabled in
                if !enabled { m.prefs.notify=false; return }
                Task { @MainActor in
                    do {
                        let allowed = try await CompletionNotice.authorize()
                        m.prefs.notify = allowed
                        if !allowed {message="通知未获授权，请在系统设置中检查 DuoLinnk 的通知权限。"}
                    } catch {message=error.localizedDescription}
                }
            }))
        } footer:{Text("仅在后台发送任务结果，不显示文件名或路径。")}
    }
    func directory(_ label:LocalizedStringKey,_ value:Binding<String>) -> some View {
        VStack(alignment:.leading,spacing:8) {
            HStack {
                Label(label,systemImage:"folder")
                Spacer()
                if !value.wrappedValue.isEmpty {Button("清除"){value.wrappedValue=""}}
                Button("选择…"){pick(false,many:false){urls in if let u=urls.first {value.wrappedValue=u.path}}}
            }
            if value.wrappedValue.isEmpty {Text("未设置").foregroundStyle(.secondary)}
            else {Text(value.wrappedValue).lineLimit(2).truncationMode(.middle).foregroundStyle(.secondary).help(value.wrappedValue)}
        }
    }
    @ViewBuilder var creation:some View {
        Section {directory("默认目标目录",$m.prefs.destination)} footer:{Text("新任务使用此目录。手动选择的目标优先。")}
        Section {
            Toggle("跳过目录中的隐藏文件及文件夹",isOn:$m.prefs.skipHidden)
            Picker("遇到目标冲突",selection:$m.prefs.stopOnConflict) {
                Text("跳过冲突项，继续创建").tag(false)
                Text("停止整批创建").tag(true)
            }
        } footer: {Text("不会覆盖已有文件。调整策略后，请对当前任务重新预检。")}
    }
    @ViewBuilder var query:some View {
        Section {
            directory("默认扫描目录",$m.prefs.scanFolder)
            Toggle("默认递归扫描子目录",isOn:$m.prefs.recursive)
            Toggle("查找历史任务中的关联路径",isOn:$m.prefs.historyPaths)
        }
        Section {
            HStack {
                Text("常用扫描范围");Spacer()
                Button("添加目录…"){pick(false){urls in
                    for u in urls where !m.prefs.folders.contains(u.path) {m.prefs.folders.append(u.path)}
                }}
            }
            ForEach(m.prefs.folders,id:\.self){path in
                HStack {Text(path).lineLimit(1).truncationMode(.middle).help(path);Spacer()
                    Button("移除"){m.prefs.folders.removeAll{$0==path}}
                }
            }
        } footer:{Text("查询时还会递归搜索这些目录以定位其他路径。不会在启动时自动扫描。")}
    }
    @ViewBuilder var history:some View {
        Section {
            Toggle("记录新建任务",isOn:$m.prefs.record)
            Picker("记录保留期限",selection:$m.prefs.days) {
                Text("永久").tag(0); Text("30 天").tag(30);Text("90 天").tag(90);Text("一年").tag(365)
            }
            let expired = m.prefs.expired(m.persisted)
            HStack {
                Text("已保存 \(m.persisted.count) 项 · 到期 \(expired.count) 项");Spacer()
                Button("查看到期记录…"){review=Review(importing:false,rows:expired)}.disabled(expired.isEmpty)
            }
        } footer:{Text("关闭后，新任务仅在当前会话显示。到期记录需手动确认移除。")}
        Section {
            HStack {
                Label("历史备份",systemImage:"externaldrive")
                Spacer()
                Button("导入…"){readBackup()}
                Button("导出…"){exportBackup()}.disabled(m.persisted.isEmpty)
            }
        } footer:{Text("JSON 备份包含本地文件路径和任务明细，不包含文件内容。")}
    }
    @ViewBuilder var finder:some View {
        Section {
            Label("查询硬链接",systemImage:"magnifyingglass")
            Label("比对两个文件",systemImage:"doc.on.doc")
            Label("添加到来源",systemImage:"plus.circle")
            Label("设为目标目录",systemImage:"folder")
        } header:{Text("在 Finder 中右键选择「服务」")}
          footer:{Text("选中文件或文件夹后使用。添加来源或选择目标只会预检，不会直接创建硬链接。")}
        Section {
            Text("若未显示，请打开系统设置 → 键盘 → 键盘快捷键 → 服务，检查 DuoLinnk 项目。")
            Button("打开键盘设置…") {
                NSWorkspace.shared.open(URL(string:"x-apple.systempreferences:com.apple.Keyboard-Settings.extension")!)
            }
        } footer:{Text("把多个文件拖到 Dock 图标可一起查询。")}
    }
    @ViewBuilder var about:some View {
        HStack(spacing:15) {
            Image(nsImage:NSApp.applicationIconImage).resizable().frame(width:68,height:68)
            VStack(alignment:.leading,spacing:5) {
                Text("DuoLinnk").font(.title.bold())
                Text("macOS · v"+version).foregroundStyle(.secondary)
            }
            Spacer()
            Link("隐私说明 ↗",destination:URL(string:"https://github.com/7s8x/DuoLinnk/blob/main/PRIVACY.md")!)
            Link("GitHub ↗",destination:URL(string:"https://github.com/7s8x/DuoLinnk")!)
        }
        Section {
            TextField("GitHub 发布仓库",text:$m.prefs.repository,prompt:Text("owner/repository")).disabled(checking)
            HStack {
                if let release {Link("查看发布页 ↗",destination:release)}
                Spacer()
                Button(checking ? LocalizedStringKey("正在检查…"):LocalizedStringKey("检查更新")){check()}.disabled(checking || m.prefs.releaseURL == nil)
                if checking {ProgressView().controlSize(.small)}
            }
        } footer:{Text(m.prefs.releaseURL == nil ? LocalizedStringKey("请填写公开仓库名，格式为 owner/repository。"):LocalizedStringKey("仅手动检查正式版。GitHub 可见仓库名和网络信息，不发送文件路径或历史记录。"))}
        .observeValue(m.prefs.repository){_ in release=nil}
    }

    func readBackup() {
        let p = NSOpenPanel()
        p.allowedContentTypes = [.json]
        guard p.runModal() == .OK,let url = p.url else {return}
        do {
            let rows = try Archive.read(Data(contentsOf:url),excluding:Set(m.jobs.map(\.id)))
            if rows.isEmpty {message="没有可导入的新任务。";return}
            review=Review(importing:true,rows:rows)
        } catch {message=error.localizedDescription}
    }
    func exportBackup() {
        let p = NSSavePanel()
        p.nameFieldStringValue = "DuoLinnk-history.json"
        p.message = m.ui("JSON 备份包含本地文件路径和任务明细，不包含文件内容。")
        p.allowedContentTypes = [.json]
        guard p.runModal() == .OK,let url = p.url else {return}
        do {try Archive(jobs:m.persisted).encode().write(to:url,options:.withoutOverwriting);message="已导出历史备份。"}
        catch {message=error.localizedDescription}
    }
    func commit(_ item:Review) {
        review=nil
        do {
            let ids = Set(item.rows.map(\.id))
            if item.importing {
                try Store().batch(insert:item.rows)
                m.jobs = (m.jobs+item.rows).sorted{$0.date>$1.date}
            } else {
                try Store().batch(forget:Array(ids))
                m.jobs.removeAll{ids.contains($0.id)}
            }
            if !m.jobs.contains(where:{$0.id==m.selected}) {m.selected=m.jobs.first?.id}
        } catch {message=error.localizedDescription}
    }
    func check() {
        guard let url = m.prefs.releaseURL,let local = Preferences.version(version) else {return}
        let repo = m.prefs.repository
        checking=true;release=nil
        Task { @MainActor in
            defer {checking=false}
            do {
                var request = URLRequest(url:url,timeoutInterval:12)
                request.setValue("DuoLinnk-macOS",forHTTPHeaderField:"User-Agent")
                let session = URLSession(configuration:ReleaseCheck.configuration())
                defer { session.finishTasksAndInvalidate() }
                let (data,response) = try await session.data(for:request)
                let tag = try ReleaseCheck.stableTag(status:(response as? HTTPURLResponse)?.statusCode ?? 0,data:data)
                guard let remote = Preferences.version(tag), repo == m.prefs.repository else { return }
                release=URL(string:"https://github.com/"+repo+"/releases/latest")
                message=local.lexicographicallyPrecedes(remote) ? m.ui("发现新版本")+" "+tag : "已是最新版本。"
            } catch let failure as Failure {
                message = failure.localizedDescription
            } catch {
                message = "暂时无法检查更新，请检查网络后重试。"
            }
        }
    }
}

private struct StoragePanel: View {
    @Environment(\.locale) private var locale
    private var ui:AppText {locale.identifier.hasPrefix("en") ? .english : .chinese}
    @State private var selected: URL?
    @State private var check: StorageCheck?
    @State private var busy = false
    @State private var confirm = false
    @State private var folder = ""
    @State private var outcome = ""
    @State private var passed = false

    private func value(_ flag: Bool?) -> LocalizedStringKey {
        guard let flag else {return "未知"}
        return flag ? "是" : "否"
    }
    var body: some View {
        Section {
            HStack {
                Label("只读检查",systemImage:"externaldrive")
                Spacer()
                if busy {ProgressView().controlSize(.small)}
                Button("选择文件夹…") {
                    pick(false,many:false) { urls in
                        if let url = urls.first { inspect(url) }
                    }
                }.disabled(busy)
            }
            if let selected {Text(selected.path).textSelection(.enabled).font(.caption)}
            if let check {
                LabeledContent("位置"){Text(LocalizedStringKey(check.kind))}
                LabeledContent("文件系统",value:check.format)
                LabeledContent("目录可写"){Text(value(check.writable))}
                LabeledContent("卷报告支持硬链接"){Text(value(check.hardLinks))}
            }
        } header: {Text("外接硬盘、NAS 与同步盘")}
          footer: {Text("只读取目录和卷信息。共享权限与同步服务可能限制实际操作。")}
        Section {
            Button("测试硬链接…") {
                folder = "DuoLinnk-Test-" + UUID().uuidString
                confirm = true
            }.disabled(busy || check?.writable != true)
            .alert(ui("确认创建测试样本？"),isPresented:$confirm) {
                Button(ui("取消"),role:.cancel) {}
                Button(ui("创建样本")){if let check {run(check,folder)}}
            } message: {
                let detail = ui("将新建以下目录，保留一个空文件及其硬链接。样本可能同步至远端。")
                Text("\(detail)\n\n\(selected?.appendingPathComponent(folder).path ?? "")")
            }
            if !outcome.isEmpty {
                Label {
                    Text(ui.message(outcome)).textSelection(.enabled)
                } icon: {
                    Image(systemName:passed ? "checkmark.circle.fill":"exclamationmark.triangle")
                        .foregroundColor(passed ? .good:.attention)
                }
            }
            if !lastSample.isEmpty {Text(lastSample).textSelection(.enabled).font(.caption)}
        } header:{Text("实际创建与核验")}
          footer:{Text("测试只验证本机当前的链接关系。同步或重新挂载后，请再次比对两个样本。")}
    }
    @State private var lastSample = ""

    @MainActor private func inspect(_ url:URL) {
        selected = url
        busy = true
        check = nil
        lastSample = ""
        outcome = ""
        passed = false
        Task {
            do {check = try await Task.detached {try StorageCheck.inspect(url)}.value}
            catch {outcome = error.localizedDescription}
            busy = false
        }
    }

    @MainActor private func run(_ snapshot:StorageCheck,_ name:String) {
        busy = true
        passed = false
        outcome = ""
        lastSample = snapshot.root.appendingPathComponent(name).path
        Task {
            do {
                try await Task.detached {try snapshot.test(folder:name)}.value
                outcome = "本机通过 · 文件身份相同，链接数为 2"
                passed = true
            } catch {outcome = error.localizedDescription}
            busy = false
        }
    }
}
