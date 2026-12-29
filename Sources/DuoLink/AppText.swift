import Foundation

/// Stored job states stay language-independent from the user's current display choice.
struct AppText: Sendable {
    private let strings: [String:String]
    static let chinese = AppText(locale:Locale(identifier:"zh-Hans"))
    static let english = AppText(locale:Locale(identifier:"en"))

    init(locale:Locale, resources:URL? = Bundle.main.resourceURL) {
        let language = locale.identifier.hasPrefix("en") ? "en" : "zh-Hans"
        let file = resources?.appendingPathComponent(language + ".lproj/Localizable.strings")
        if let file, let data = try? Data(contentsOf:file),
           let values = try? PropertyListSerialization.propertyList(from:data,format:nil) as? [String:String] {
            strings = values
        } else {strings = [:]}
    }

    func callAsFunction(_ key:String) -> String { strings[key] ?? key }

    func format(_ key:String, _ values:CVarArg...) -> String {
        String(format:self(key),arguments:values)
    }

    func message(_ value:String) -> String {
        if let translated = strings[value] {return translated}
        if value.hasSuffix(" 项待处理"), let n = Int(value.prefix(while:{$0.isNumber})) {
            return format("%lld 项待处理",n)
        }
        // Only translate the message prefix. Never substitute text in a path.
        for separator in [" · "," (errno "] {
            if let range = value.range(of:separator),
               let prefix = strings[String(value[..<range.lowerBound])] {
                return prefix + value[range.lowerBound...]
            }
        }
        return value
    }
}
