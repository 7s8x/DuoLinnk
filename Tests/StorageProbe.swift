import Foundation

@main struct StorageProbe {
    static func main() {
        do {
            let args = CommandLine.arguments
            guard args.count == 2 || (args.count == 4 && args[2] == "--sample") else {throw Failure("需要目录路径")}
            let check = try StorageCheck.inspect(URL(fileURLWithPath:args[1],isDirectory:true))
            print(check.kind,check.format,"hardLinks",check.hardLinks as Any,"writable",check.writable,"UUID available",check.uuid != nil)
            if args.count == 4 {
                try check.test(folder:args[3])
                print("PASS · linkat, device, inode, nlink=2")
            } else if check.root.lastPathComponent.hasPrefix("DuoLinnk-Test-") {
                let files = ["sample.txt","linked.txt"].map{ check.root.appendingPathComponent($0,isDirectory:false) }
                let report = Engine().report(files,deep:false,scopes:[])
                guard report.stats.multi == 1, report.stats.paths == 2, report.stats.warnings == 0,
                      report.stats.missing == 0 else {throw Failure("样本未通过双路径核验")}
                print("PASS · query: one identity, two paths, no warnings")
            }
        } catch { print(error.localizedDescription); exit(1) }
    }
}
