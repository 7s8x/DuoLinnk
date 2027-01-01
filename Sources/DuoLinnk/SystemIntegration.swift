import SwiftUI
import UserNotifications

enum FinderAction:String,CaseIterable {
    case query,compare,source,destination

    static func files(_ pasteboard:NSPasteboard) -> [URL] {
        let read = pasteboard.readObjects(forClasses:[NSURL.self],options:[.urlReadingFileURLsOnly:true]) as? [URL] ?? []
        if !read.isEmpty {return read}
        let paths = pasteboard.propertyList(forType:.init("NSFilenamesPboardType")) as? [String] ?? []
        return paths.filter{$0.hasPrefix("/")}.map{URL(fileURLWithPath:$0)}
    }

    func checked(_ urls:[URL]) throws -> [URL] {
        var seen = Set<String>()
        guard !urls.isEmpty,urls.allSatisfy({$0.isFileURL && ($0.host ?? "").isEmpty && $0.path.hasPrefix("/")}) else {
            throw Failure("请选择本地文件或文件夹。")
        }
        let items = urls.filter{seen.insert($0.path).inserted}
        switch self {
        case .compare:
            guard items.count == 2,items.allSatisfy({fact($0)?.file == true}) else {throw Failure("请选中两个不同路径的普通文件。")}
        case .destination:
            guard items.count == 1,let first = items.first,fact(first)?.dir == true else {throw Failure("请选择一个目标文件夹。")}
        case .source:
            guard items.allSatisfy({u in guard let f = fact(u) else {return false}; return f.file || f.dir}) else {
                throw Failure("来源只支持普通文件和文件夹。")
            }
        case .query: break
        }
        return items
    }
}

extension Model {
    func receive(_ action:FinderAction,urls:[URL]) throws {
        guard !running else {throw Failure("任务正在进行，请在结束后重试。")}
        let items = try action.checked(urls)
        switch action {
        case .query: scan(items)
        case .compare: pair = items.map{Optional($0)}; compare = true; page = 0
        case .source: page = 1; add(items)
        case .destination: page = 1; dest = items[0]; preview()
        }
    }

    // SwiftUI can deliver one open event per file in a single Finder selection.
    func enqueueOpen(_ url:URL) {
        guard url.isFileURL else {return}
        incoming.append(url)
        pendingOpen?.cancel()
        pendingOpen = Task { @MainActor in
            do {try await Task.sleep(nanoseconds:150_000_000)} catch {return}
            let urls = incoming
            incoming.removeAll()
            pendingOpen = nil
            do {try receive(.query,urls:urls)} catch {self.error = error.localizedDescription}
        }
    }

    func chooseFiles(_ action:FinderAction) {
        guard !running else {return}
        pick(action != .destination,many:action != .destination,dirs:action != .compare) { urls in
            do {try receive(action,urls:urls)} catch {self.error = error.localizedDescription}
        }
    }
}

enum CompletionNotice {
    static func authorize() async throws -> Bool {
        try await UNUserNotificationCenter.current().requestAuthorization(options:[.alert])
    }
    @MainActor static func send(_ model:Model,_ text:String) {
        guard model.prefs.notify == true,!NSApp.isActive else {return}
        let content = UNMutableNotificationContent()
        content.title = "DuoLinnk"
        content.body = model.ui.message(text)
        UNUserNotificationCenter.current().add(UNNotificationRequest(identifier:UUID().uuidString,content:content,trigger:nil)) { error in
            if error != nil {Task { @MainActor in NSApp.requestUserAttention(.informationalRequest) }}
        }
    }
}

@MainActor final class SystemBridge:NSObject,NSApplicationDelegate {
    lazy var model:Model = .shared
    var reveal: (() -> Void)?
    func applicationDidFinishLaunching(_ notification:Notification) {
        NSApp.servicesProvider = self
    }
    func application(_ application:NSApplication, open urls:[URL]) {
        for url in urls {model.enqueueOpen(url)}
        bringForward()
    }

    private func bringForward() {
        reveal?()
        if #available(macOS 14,*) {NSApp.activate()}
        else {NSApp.activate(ignoringOtherApps:true)}
        if let window = NSApp.windows.first(where:{$0.identifier?.rawValue == "main"}) {
            if window.isMiniaturized {window.deminiaturize(nil)}
            window.makeKeyAndOrderFront(nil)
        }
    }

    @objc(duoLinkSelection:userData:error:)
    func duoLinkSelection(_ board:NSPasteboard,userData:String?,error out:AutoreleasingUnsafeMutablePointer<NSString?>) {
        guard let action = FinderAction(rawValue:userData ?? "") else {out.pointee=model.ui("未知 DuoLinnk 操作") as NSString;return}
        do {
            try model.receive(action,urls:FinderAction.files(board))
            bringForward()
        } catch {out.pointee=model.ui.message(error.localizedDescription) as NSString}
    }

    func applicationDockMenu(_ sender:NSApplication) -> NSMenu? {
        let menu = NSMenu()
        for index in workspaceOrder {
            let name = tabs[index]
            let item = menu.addItem(withTitle:model.ui(name),action:#selector(selectPage(_:)),keyEquivalent:"")
            item.target = self
            item.tag = index
            item.image = NSImage(systemSymbolName:symbols[index],accessibilityDescription:nil)
        }
        return menu
    }
    @objc private func selectPage(_ sender:NSMenuItem) {
        model.selectWorkspace(sender.tag)
        if model.page == 0 {model.compare = false}
        bringForward()
    }

    func applicationShouldTerminate(_ sender:NSApplication) -> NSApplication.TerminateReply {
        guard model.running || model.copyTask != nil || model.linkTask != nil else {return .terminateNow}
        let alert = NSAlert()
        alert.messageText = model.ui("DuoLinnk 仍在处理任务")
        alert.informativeText = model.ui("退出将取消等待队列，保留已完成文件和已保存的续传进度。")
        alert.addButton(withTitle:model.ui("继续运行"))
        alert.addButton(withTitle:model.ui("取消任务并退出"))
        guard alert.runModal() == .alertSecondButtonReturn else {return .terminateCancel}
        let link = model.linkTask
        model.links.queue = []
        model.cancelLinks()
        let copy = model.copyTask
        model.copies.queue = []
        model.cancelCopy()
        let task = model.task
        task?.cancel()
        Task { @MainActor in
            await link?.value
            await copy?.value
            await task?.value
            sender.reply(toApplicationShouldTerminate:!model.running && model.copyTask == nil && model.linkTask == nil && model.error.isEmpty)
        }
        return .terminateLater
    }
}
