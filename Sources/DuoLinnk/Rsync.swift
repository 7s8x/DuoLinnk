import Foundation
import Darwin

// Local, mounted paths only. Never reinterpret an SMB mount as a remote endpoint.
struct RsyncStage {
    let directory:Int32
    let folder:String
    let identity:Key
    let file:Int32

    func finish(in parent:Int32) {
        defer {close(directory)}
        var s = stat()
        if fstatat(parent,folder,&s,AT_SYMLINK_NOFOLLOW) == 0, Fact(s).key == identity {
            unlinkat(parent,folder,AT_REMOVEDIR)
        }
    }
}

struct RsyncTool:Codable {
    let path:String
    let stamp:CopyStamp
    let version:String

    static let candidates = ["/usr/bin/rsync","/opt/homebrew/bin/rsync","/usr/local/bin/rsync"]
    static var available:[String] {candidates.filter { FileManager.default.isExecutableFile(atPath:$0) }}

    static func probe(_ selected:String) throws -> Self {
        let url = URL(fileURLWithPath:selected).resolvingSymlinksInPath()
        var s = stat()
        guard selected.hasPrefix("/"), lstat(url.path,&s) == 0, Fact(s).file, !Fact(s).cloud,
              access(url.path,X_OK) == 0 else {throw Failure("rsync 不可用")}
        let process = Process(), output = Pipe()
        process.executableURL = url
        process.arguments = ["--version"]
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        process.standardInput = FileHandle.nullDevice
        process.environment = ["PATH":"/usr/bin:/bin","LC_ALL":"C"]
        try process.run()
        let deadline = Date().addingTimeInterval(5)
        while process.isRunning {
            if Task.isCancelled || Date() > deadline {process.terminate(); throw Failure("rsync 探测超时")}
            Thread.sleep(forTimeInterval:0.02)
        }
        output.fileHandleForWriting.closeFile()
        let line = String(decoding:output.fileHandleForReading.readDataToEndOfFile(),as:UTF8.self).split(separator:"\n").first.map(String.init) ?? ""
        guard process.terminationStatus == 0, line.hasPrefix("openrsync:") || line.hasPrefix("rsync  version 3.") || line.hasPrefix("rsync version 3.") else {throw Failure("rsync 版本不支持")}
        return Self(path:url.path,stamp:CopyStamp(s),version:line)
    }

    // Stage into a new private directory, never pass a user's existing file to rsync.
    func stage(source:URL, parent:URL, directory:Int32, gate:CopyGate) throws -> RsyncStage {
        var s = stat()
        guard lstat(path,&s) == 0, Fact(s).file, CopyStamp(s) == stamp,
              source.isFileURL, source.path.hasPrefix("/"), parent.path.hasPrefix("/") else {throw Failure("rsync 程序已变化")}
        let folder = ".duolinnk-rsync-"+UUID().uuidString
        guard mkdirat(directory,folder,0o700) == 0 else {throw CopyIOError(folder)}
        let stage = openat(directory,folder,O_RDONLY|O_DIRECTORY|O_NOFOLLOW)
        guard stage >= 0 else {throw CopyIOError(folder)}
        var owned = stat()
        guard fstat(stage,&owned) == 0 else {close(stage); throw CopyIOError(folder)}
        var handedOff = false
        defer {
            if !handedOff {
                close(stage)
                if fstatat(directory,folder,&s,AT_SYMLINK_NOFOLLOW) == 0, Fact(s).key == Fact(owned).key {
                    unlinkat(directory,folder,AT_REMOVEDIR)
                }
            }
        }
        let destination = parent.appendingPathComponent(folder).appendingPathComponent("payload")
        guard fact(destination.deletingLastPathComponent())?.key == Fact(owned).key else {throw Failure("目标目录已变化")}
        let process = Process()
        process.executableURL = URL(fileURLWithPath:path)
        process.arguments = ["--",source.path,destination.path]
        process.environment = ["PATH":"/usr/bin:/bin","LC_ALL":"C"]
        process.standardInput = FileHandle.nullDevice
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try gate.checkpoint()
        try process.run()
        while process.isRunning {
            if Task.isCancelled {process.terminate(); process.waitUntilExit(); throw CancellationError()}
            Thread.sleep(forTimeInterval:0.04)
        }
        try gate.checkpoint()
        guard process.terminationStatus == 0 else {
            if [10,12,30,35].contains(process.terminationStatus) {throw CopyIOError("rsync",code:ETIMEDOUT)}
            throw Failure("rsync 复制失败 · "+String(process.terminationStatus))
        }
        let fd = openat(stage,"payload",O_RDONLY|O_NOFOLLOW|O_NONBLOCK)
        guard fd >= 0 else {throw Failure("rsync 复制失败")}
        defer {close(fd)}
        guard fstat(fd,&s) == 0, Fact(s).file, s.st_nlink == 1, fchmod(fd,0o600) == 0 else {
            throw Failure("rsync 复制失败")
        }
        // Keep the private directory pinned until the common publication step.
        let key = Fact(s).key
        let output = openat(stage,"payload",O_RDWR|O_NOFOLLOW|O_NONBLOCK)
        guard output >= 0 else {throw CopyIOError("payload")}
        guard fstat(output,&s) == 0, Fact(s).key == key else {
            close(output)
            throw Failure("目标已变化")
        }
        handedOff = true
        return RsyncStage(directory:stage,folder:folder,identity:Fact(owned).key,file:output)
    }
}
