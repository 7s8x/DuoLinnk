import SwiftUI
import UniformTypeIdentifiers

// Select the artwork by layout size, independent of display scale or Dock cache.
@MainActor struct BrandIcon: View {
    let size: CGFloat
    var body: some View {
        let name = size <= 48 ? "DuoLinnk-Mark" : "DuoLinnk-Compact"
        let icon = Bundle.main.url(forResource:name,withExtension:"png").flatMap { NSImage(contentsOf:$0) }
        Image(nsImage:icon ?? NSApp.applicationIconImage)
            .resizable().interpolation(.high).frame(width:size,height:size)
            .accessibilityHidden(true)
    }
}

let tabs = ["查询","硬链接","历史","复制"]
// Page IDs are persisted. Only the display order and shortcut positions change.
let workspaceOrder = [1,3,0,2]
let symbols = ["magnifyingglass","link","clock.arrow.circlepath","doc.on.doc"]
@main struct DuoLinnkApp: App {
    @NSApplicationDelegateAdaptor(SystemBridge.self) var bridge
    @Environment(\.openWindow) private var openWindow
    @StateObject var model = Model.shared
    @AppStorage("theme") var theme = 0
    var body: some Scene {
        Window("DuoLinnk",id:"main") {
            Shell(m:model)
                .environment(\.locale,model.prefs.locale)
                .preferredColorScheme(theme == 0 ? nil : theme == 1 ? .light : .dark)
                .onAppear { bridge.reveal = { openWindow(id:"main") } }
                .interactiveDismissDisabled(model.running || model.copyTask != nil || model.linkTask != nil)
        }
        .windowToolbarStyle(.unified(showsTitle: false))
        .defaultSize(width:1120,height:742)
        .commands {
            CommandGroup(after:.newItem) {
                Button(model.ui("查询文件或文件夹…")){model.chooseFiles(.query)}.keyboardShortcut("o").disabled(model.running)
                Button(model.ui("比对两个文件…")){model.chooseFiles(.compare)}.keyboardShortcut("b",modifiers:[.command,.shift]).disabled(model.running)
                Button(model.ui("添加到来源…")){model.chooseFiles(.source)}.keyboardShortcut("o",modifiers:[.command,.shift]).disabled(model.running)
                Button(model.ui("设为目标目录…")){model.chooseFiles(.destination)}.keyboardShortcut("d",modifiers:[.command,.shift]).disabled(model.running)
            }
            CommandMenu(model.ui("工作区")) {
                Button(model.ui("搜索当前列表")){model.focusSearch.send(model.page)}.keyboardShortcut("f")
                    .disabled(model.running || (model.page != 2 && (model.page != 0 || model.compare || model.inputs.isEmpty)))
                Button(model.ui("刷新查询")){model.scan()}.keyboardShortcut("r").disabled(model.page != 0 || model.compare || model.inputs.isEmpty || model.running)
                Button(model.ui("取消任务")){if model.page == 1 && model.linkTask != nil && !model.running {model.cancelLinks()} else if model.page == 3 && model.copyTask != nil {model.cancelCopy()} else {model.task?.cancel()}}.keyboardShortcut(".").disabled(!model.running && !(model.page == 3 && model.copyTask != nil) && !(model.page == 1 && model.linkTask != nil))
                Divider()
                ForEach(workspaceOrder.indices,id:\.self) { position in
                    let page = workspaceOrder[position]
                    Button(model.ui(tabs[page])) { model.selectWorkspace(page) }
                        .keyboardShortcut(KeyEquivalent(Character(String(position + 1))))
                }
                Button(model.ui("导出 CSV")) { model.export() }.keyboardShortcut("e").disabled(model.running || model.filtering || model.visible.isEmpty || model.page != 0 || model.compare)
            }
        }
        Settings {
            PreferencesView(m:model)
                .environment(\.locale,model.prefs.locale)
                .preferredColorScheme(theme == 0 ? nil : theme == 1 ? .light : .dark)
        }
    }
}

func pick(_ files:Bool = true, many:Bool = true, dirs:Bool = true, _ action:([URL])->Void) {
    let panel = NSOpenPanel()
    panel.canChooseDirectories = dirs
    panel.canChooseFiles = files
    panel.allowsMultipleSelection = many
    if panel.runModal() == .OK { action(panel.urls) }
}
extension Color {
    private static func adaptive(_ light:UInt32,_ dark:UInt32) -> Color {
        Color(nsColor:NSColor(name:nil) { appearance in
            let darkMode = appearance.bestMatch(from:[.darkAqua,.aqua]) == .darkAqua
            let value = darkMode ? dark : light
            return NSColor(srgbRed:CGFloat(value >> 16)/255,green:CGFloat((value >> 8) & 255)/255,
                           blue:CGFloat(value & 255)/255,alpha:1)
        })
    }
    static let selectionBlue = adaptive(0x0864c9,0x125eb1)
    static let good = adaptive(0x087446,0x63e6aa)
    static let attention = adaptive(0x994a00,0xffbd72)
    static let panelSurface = adaptive(0xffffff,0x303136)
    static let panelBorder = adaptive(0xd9dfe7,0x505259)
}

extension View {
    @ViewBuilder func observeValue<V:Equatable>(_ value:V, perform:@escaping(V)->Void) -> some View {
        if #available(macOS 14,*) {onChange(of:value){_,next in perform(next)}}
        else {onChange(of:value,perform:perform)}
    }
    func card() -> some View {
        background(Color.panelSurface,in:RoundedRectangle(cornerRadius:13))
            .overlay(RoundedRectangle(cornerRadius:13).stroke(Color.panelBorder))
    }
    func filesDrop(_ receive:@escaping ([URL])->Void) -> some View {
        dropDestination(for:URL.self) { urls,_ in
            let local = urls.filter(\.isFileURL)
            guard !local.isEmpty else { return false }
            receive(local); return true
        }
    }
}
struct SearchBox:View {
    let prompt:LocalizedStringKey
    @Binding var term:String
    let focus:FocusState<Bool>.Binding

    var body:some View {
        HStack(spacing:5) {
            Image(systemName:"magnifyingglass").foregroundStyle(.secondary).accessibilityHidden(true)
            TextField(prompt,text:$term).textFieldStyle(.plain).focused(focus)
            if !term.isEmpty {
                Button {term = ""; focus.wrappedValue = true} label:{Image(systemName:"xmark.circle.fill")}
                    .buttonStyle(.plain).help("清空搜索").accessibilityLabel("清空搜索")
            }
        }.padding(.horizontal,7).frame(minHeight:26)
         .background(Color(nsColor:.textBackgroundColor),in:RoundedRectangle(cornerRadius:6))
         .overlay(RoundedRectangle(cornerRadius:6).stroke(focus.wrappedValue ? Color.accentColor:Color.panelBorder,lineWidth:focus.wrappedValue ? 2:1).allowsHitTesting(false))
    }
}
struct Shell:View {
    @ObservedObject var m:Model
    @AppStorage("showSidebar") private var sidebar = true
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceTransparency) private var opaque
    @Environment(\.colorSchemeContrast) private var contrast

    var body:some View {
        HStack(spacing:0) {
            if sidebar {
                VStack(alignment:.leading,spacing:5) {
                    HStack {
                        BrandIcon(size:48)
                        Text("DuoLinnk").font(.system(size:23,weight:.bold))
                    }.padding(.bottom,28)
                    Text("工作区").font(.caption.bold()).foregroundStyle(.secondary).padding(.leading,14)
                    ForEach(workspaceOrder,id:\.self) { i in
                        Button { m.selectWorkspace(i) } label:{
                            HStack(spacing:12) {
                                Image(systemName:symbols[i]).frame(width:20).foregroundColor(m.page == i ? .white:.blue)
                                Text(LocalizedStringKey(tabs[i])).lineLimit(1).minimumScaleFactor(0.8); Spacer(minLength:0)
                                let count = i == 1 ? m.links.count : i == 3 ? m.copies.count : 0
                                if count > 0 { Text(String(count)).font(.caption.bold()).padding(.horizontal,7).padding(.vertical,2).background(.secondary.opacity(0.18),in:Capsule()) }
                            }.padding(.horizontal,14).frame(height:42).contentShape(Rectangle())
                        }.buttonStyle(.plain).foregroundColor(m.page == i ? .white:.primary)
                        .background(m.page == i ? Color.selectionBlue:Color.clear,in:RoundedRectangle(cornerRadius:12))
                        .accessibilityAddTraits(m.page == i ? .isSelected:[])
                    }
                    Spacer()
                    if m.links.active != nil { LinkMini(m:m) }
                    if m.copies.active != nil { CopyMini(m:m) }
                    Divider()
                    if #available(macOS 14,*) {
                        SettingsLink { Label("设置",systemImage:"slider.horizontal.3") }.buttonStyle(.plain).padding(12)
                    } else {
                        Button("设置") { NSApp.sendAction(Selector(("showSettingsWindow:")),to:nil,from:nil) }.buttonStyle(.plain).padding(12)
                    }
                }.font(.system(size:15,weight:.medium)).padding(.horizontal,15).padding(.top,16).padding(.bottom,12)
                .frame(width:212)
                .background(LinearGradient(colors:[.blue.opacity(scheme == .dark ? 0.14:0.08),.cyan.opacity(scheme == .dark ? 0.06:0.14)],startPoint:.top,endPoint:.bottom))
                .background { if opaque || contrast == .increased { Color(nsColor:.windowBackgroundColor) } else { Rectangle().fill(.thinMaterial) } }
                Divider()
            }
            VStack(spacing:0) {
                HStack(spacing:16) {
                    Text(LocalizedStringKey(tabs[m.page])).font(.title2.bold()); Spacer()
                    if m.page == 0 {
                        Picker("查询方式",selection:$m.compare) { Text("文件与目录").tag(false); Text("双文件比对").tag(true) }
                            .labelsHidden().pickerStyle(.segmented).frame(width:235)
                    } else if m.page == 2 {
                        Picker("任务类型",selection:$m.showCopies) {
                            Text("硬链接").tag(false)
                            Text("复制").tag(true)
                        }.labelsHidden().pickerStyle(.segmented).frame(width:235)
                    } else if m.page == 3 {
                        CopyTabs(m:m)
                    } else if m.page == 1 {
                        LinkTabs(m:m)
                    }
                }.frame(height:62)
                ZStack {
                    if m.page == 3 { CopyPage(m:m) }
                    Query(m:m).visible(m.page == 0)
                    if m.page == 1 { Creation(m:m) }
                    History(m:m).id(m.linkHistoryView).visible(m.page == 2 && !m.showCopies)
                    if m.page == 2 && m.showCopies {CopyHistory(m:m)}
                }.disabled(m.running && m.page != 3 && !(m.page == 1 && m.links.showing))
                if m.running {
                    HStack { ProgressView().controlSize(.small); Text(m.busy).lineLimit(1).truncationMode(.middle).help(m.busy); Spacer(); Button("取消任务") { m.task?.cancel() } }.padding(.vertical,12)
                }
            }.padding(.horizontal,28).frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.top).background(Color(nsColor:.windowBackgroundColor).overlay(Color.blue.opacity(0.022)))
        }.frame(minWidth:980,minHeight:690)
        .toolbar {
            ToolbarItem(placement: .navigation) {
                Button { sidebar.toggle() } label: {
                    Image(systemName: "sidebar.left")
                }
                .help(m.ui(sidebar ? "收起侧边栏" : "展开侧边栏"))
                .accessibilityLabel(m.ui(sidebar ? "收起侧边栏" : "展开侧边栏"))
            }
        }
        .alert("DuoLinnk",isPresented:Binding(get:{!m.error.isEmpty},set:{if !$0 {m.error = ""}})) { Button(m.ui("好")){m.error = ""} } message:{Text(m.ui.message(m.error))}
    }
}
extension View {
    func visible(_ show:Bool) -> some View {
        self.frame(width:show ? nil:0,height:show ? nil:0).clipped().opacity(show ? 1:0).allowsHitTesting(show).accessibilityHidden(!show)
    }
}
struct Stats:View {
    let values:[Int],names:[String],icons:[String]
    var measured = true
    @Environment(\.colorScheme) private var scheme
    var colors:[Color] {
        scheme == .dark ? [.cyan,.mint,Color(red:0.82,green:0.62,blue:1),.attention,.pink] :
            [.selectionBlue,.good,.purple,.attention,.red]
    }
    var body:some View {
        HStack {
            ForEach(values.indices,id:\.self) { i in
                if i>0 { Divider().frame(height:36) }
                HStack(spacing:12) {
                    Image(systemName:icons[i]).font(.title3).foregroundColor(colors[i]).accessibilityHidden(true).frame(width:36,height:36).background(colors[i].opacity(0.12),in:Circle())
                    VStack(alignment:.leading) { Text(measured ? values[i].formatted() : "—").font(.title.bold()).lineLimit(1).minimumScaleFactor(0.7); Text(LocalizedStringKey(names[i])).font(.caption).foregroundStyle(.secondary).lineLimit(1).minimumScaleFactor(0.82) }
                }.frame(maxWidth:.infinity).accessibilityElement(children:.combine)
            }
        }.padding(.vertical,16)
    }
}
struct Place:View {
    let url:URL
    var name:String? = nil
    var body:some View {
        HStack(spacing:12) {
            Image(nsImage:NSWorkspace.shared.icon(forFile:url.path)).resizable().frame(width:40,height:40)
            VStack(alignment:.leading) {
                Text(name ?? url.lastPathComponent).font(.headline).lineLimit(1)
                Text(url.path).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle).help(url.path)
            }
            Spacer()
        }
    }
}
struct PathRow:View {
    let url:URL
    let label:String
    var body:some View {
        HStack {
            Image(systemName:"folder.fill").foregroundColor(.blue)
            Text(url.path).lineLimit(1).truncationMode(.middle).textSelection(.enabled).help(url.path)
            Text(LocalizedStringKey(label)).font(.caption).foregroundStyle(.secondary)
            Spacer()
            Button { NSWorkspace.shared.activateFileViewerSelecting([url]) } label:{Image(systemName:"folder")}.help("在 Finder 中显示").accessibilityLabel("在 Finder 中显示")
            Button { NSPasteboard.general.clearContents(); NSPasteboard.general.setString(url.path,forType:.string) } label:{Image(systemName:"doc.on.doc")}.help("复制路径").accessibilityLabel("复制路径")
        }.buttonStyle(.plain)
    }
}
struct Empty:View {
    var symbol:String
    var title:String
    var caption:String
    var body:some View {
        VStack(spacing:14) {
            Image(systemName:symbol).font(.system(size:48,weight:.light)).foregroundColor(.blue)
            Text(LocalizedStringKey(title)).font(.title2.bold())
            Text(LocalizedStringKey(caption)).foregroundStyle(.secondary)
        }.frame(maxWidth:.infinity,maxHeight:.infinity).background(Color.blue.opacity(0.035),in:RoundedRectangle(cornerRadius:16))
        .overlay(RoundedRectangle(cornerRadius:16).stroke(.blue.opacity(0.36),style:StrokeStyle(lineWidth:1,dash:[6,5])))
        .contentShape(Rectangle())
    }
}
