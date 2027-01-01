import Foundation

struct Preferences: Codable,Equatable {
    var start = 1
    var language = "auto"
    var destination = ""
    var skipHidden = false
    var stopOnConflict = false
    var scanFolder = ""
    var recursive = true
    var historyPaths = true
    var folders = [String]()
    var record = true
    var notify:Bool?
    var days = 0
    var repository = "7s8x/DuoLinnk"

    static let key = "DuoLink.settings.1"
    static func load(_ defaults:UserDefaults = .standard) -> Self {
        guard let data = defaults.data(forKey:key),let value = try? JSONDecoder().decode(Self.self,from:data),
              (0...3).contains(value.start) else {return Self()}
        var prefs = value
        if ["", "7s8x/duolink"].contains(prefs.repository.lowercased()) { prefs.repository = "7s8x/DuoLinnk" }
        return prefs
    }
    func save(_ defaults:UserDefaults = .standard) {
        if let data = try? JSONEncoder().encode(self) { defaults.set(data,forKey:Self.key) }
    }
    var locale: Locale {
        let english = language == "en" || (language == "auto" && Locale.preferredLanguages.first?.hasPrefix("en") == true)
        return Locale(identifier:english ? "en":"zh-Hans")
    }
    var ui:AppText {locale.identifier.hasPrefix("en") ? .english : .chinese}
    var defaultDestination:URL? { destination.isEmpty ? nil:URL(fileURLWithPath:destination,isDirectory:true) }
    func expired(_ jobs:[Job], now:Date = Date()) -> [Job] {
        guard days>0,let cutoff = Calendar.current.date(byAdding:.day,value:-days,to:now) else {return []}
        return jobs.filter{$0.date < cutoff}
    }
    var releaseURL:URL? {
        guard !repository.contains(where: { $0.isWhitespace }), repository.range(of:"^[A-Za-z0-9_-]+/[A-Za-z0-9_-][A-Za-z0-9._-]*$",options:.regularExpression) != nil else { return nil }
        return URL(string:"https://api.github.com/repos/"+repository+"/releases/latest")
    }
    static func version(_ tag:String) -> [Int]? {
        let raw = tag.hasPrefix("v") ? String(tag.dropFirst()) : tag
        let parts = raw.split(separator:".",omittingEmptySubsequences:false)
        guard parts.allSatisfy({ $0.allSatisfy { $0.isASCII && $0.isNumber } }) else {return nil}
        let values = parts.compactMap{Int($0)}
        guard values.count == 3,parts.count == 3,values.allSatisfy({$0>=0}) else {return nil}
        return values
    }
}

enum ReleaseCheck {
    static func configuration() -> URLSessionConfiguration {
        let config = URLSessionConfiguration.ephemeral
        config.httpCookieStorage = nil
        config.httpShouldSetCookies = false
        config.urlCredentialStorage = nil
        config.urlCache = nil
        config.timeoutIntervalForResource = 20
        return config
    }

    static func stableTag(status:Int, data:Data) throws -> String {
        switch status {
        case 404: throw Failure("未找到公开仓库或正式版，请检查仓库名称。")
        case 403,429: throw Failure("GitHub 拒绝请求或已达到频率限制，请稍后重试。")
        case 200: break
        default: throw Failure("暂时无法检查更新，请检查网络后重试。")
        }
        struct Release:Decodable {
            let tag_name:String
            let draft:Bool
            let prerelease:Bool
        }
        guard let item = try? JSONDecoder().decode(Release.self,from:data),
              !item.draft, !item.prerelease, Preferences.version(item.tag_name) != nil else {
            throw Failure("未找到可识别的正式版本，请检查仓库地址和版本标签。")
        }
        return item.tag_name
    }
}

struct Archive:Codable {
    var format = "DuoLink.macOS.1"
    var jobs:[Job]
    func encode() throws -> Data {
        var export = self
        for i in jobs.indices where jobs[i].entries.contains(where:{$0.conversion != nil}) {
            for j in jobs[i].entries.indices where jobs[i].entries[j].conversion != nil {
                export.jobs[i].entries[j].conversion = nil
            }
        }
        return try JSONEncoder().encode(export)
    }
    static func read(_ data:Data, excluding existing:Set<UUID>) throws -> [Job] {
        let archive = try JSONDecoder().decode(Self.self,from:data)
        guard archive.format == "DuoLink.macOS.1" else {throw Failure("不支持的备份格式")}
        var seen = existing
        var accepted = [Job]()
        for var job in archive.jobs where seen.insert(job.id).inserted {
            job.checkpoint = nil
            guard valid(job.dest), !job.sources.isEmpty else {throw Failure("目标路径无效")}
            var roots = [String:[String]]()
            var prefixes = Set<String>()
            for source in job.sources {
                let parts = source.prefix.split(separator:"/").map(String.init)
                guard valid(source.url),!source.prefix.hasPrefix("/"),!parts.contains(".."),!parts.contains("."),
                      !inside(job.dest,source.url), roots[source.url.path] == nil else {throw Failure("来源路径无效")}
                var base = job.dest.pathComponents
                for part in parts { base.append(part); prefixes.insert(NSString.path(withComponents:base)) }
                roots[source.url.path] = base + [source.url.lastPathComponent]
            }
            var destinations = Set<String>()
            for i in job.entries.indices {
                let e = job.entries[i]
                guard valid(e.src),valid(e.dst),destinations.insert(e.dst.path).inserted else {throw Failure("明细路径无效")}
                if e.dir && e.key == nil && prefixes.contains(e.dst.path) {
                    guard roots[e.src.path] != nil else {throw Failure("目录映射无效")}
                } else {
                    var path = e.src
                    while roots[path.path] == nil && path.path != "/" { path.deleteLastPathComponent() }
                    guard let base = roots[path.path],base + Array(e.src.pathComponents.dropFirst(path.pathComponents.count)) == e.dst.pathComponents else {throw Failure("明细与任务目录不符")}
                }
                if let raw = e.linkBackup {
                    let backup = URL(fileURLWithPath:raw)
                    let leaf = backup.lastPathComponent
                    guard raw == backup.path, valid(backup),
                          backup.deletingLastPathComponent().path == e.dst.deletingLastPathComponent().path,
                          leaf.hasPrefix("DuoLinnk-"),leaf.hasSuffix(".backup"),
                          UUID(uuidString:String(leaf.dropFirst(9).dropLast(7))) != nil else {
                        throw Failure("明细路径无效")
                    }
                }
                // Imported history never authorizes filesystem recovery.
                job.entries[i].conversion = nil
                job.entries[i].check = ""
            }
            job.verified = nil
            job.changes = nil
            accepted.append(job)
        }
        return accepted
    }
    private static func valid(_ u:URL) -> Bool {
        u.isFileURL && (u.host ?? "").isEmpty && u.path.hasPrefix("/") && u.path != "/" &&
        !u.pathComponents.contains("..") && !u.pathComponents.contains(".") && !u.path.contains("\0")
    }
}
