import Foundation
import Darwin

struct LinkComparison {
    let source:CopyStamp
    let conflict:CopyConflict
    var equal:Bool {
        conflict.sourceHash != nil && conflict.sourceHash == conflict.targetHash && source.bytes == conflict.target.bytes
    }
}

struct LinkProgress {
    var current = ""
    var made = 0, failed = 0, skipped = 0, directories = 0, done = 0
}

struct LinkControl {
    var approved = [String:LinkComparison]()
    var gate = CopyGate()
    var update:(LinkProgress)->Void = {_ in}
}

extension Engine {
    func compareLink(_ entry:Entry,root:Key) throws -> LinkComparison {
        var s = stat()
        guard entry.result == "同名冲突", lstat(entry.src.path,&s) == 0, Fact(s).file,
              Fact(s).key == entry.key, !Fact(s).cloud, s.st_dev == root.dev else {throw Failure("来源已变化")}
        let source = CopyStamp(s)
        guard lstat(entry.dst.path,&s) == 0, Fact(s).file, !Fact(s).cloud else {throw Failure("目标已变化")}
        let options = CopyOptions(incremental:true,strict:s.st_size == source.bytes)
        let conflict = try classifyCopy(entry,source:source,method:nil,options:options,history:nil,root:root)
        return LinkComparison(source:source,conflict:conflict)
    }

    // Only session approvals reach this method. History never grants replacement permission.
    func convertLink(_ entry:Entry, parent:Key, comparison:LinkComparison, gate:CopyGate,
                     prepare:(String)throws->Void) throws -> String {
        let source = comparison.source
        guard comparison.equal, source.key == entry.key, entry.result == "同名冲突",
              source.key != comparison.conflict.target.key else {throw Failure("请重新核验")}
        let path = entry.dst.deletingLastPathComponent()
        let fd = try directory(path,dev:parent.dev)
        defer {close(fd)}
        let input = try directory(entry.src.deletingLastPathComponent(),dev:parent.dev)
        defer {close(input)}
        var s = stat()
        func validateSource() throws {
            guard fstat(fd,&s) == 0, Fact(s).key == parent, fact(path)?.key == parent,
                  fstatat(input,entry.src.lastPathComponent,&s,AT_SYMLINK_NOFOLLOW) == 0,
                  Fact(s).file, !Fact(s).cloud, CopyStamp(s) == source, fact(entry.src)?.key == source.key
            else {throw Failure("来源已变化")}
        }
        try validateSource()
        guard try checkedHash(entry.src,stamp:source,gate:gate) == comparison.conflict.sourceHash else {
            throw Failure("来源已变化")
        }
        let tmp = ".duolinnk-link-" + UUID().uuidString
        guard linkat(input,entry.src.lastPathComponent,fd,tmp,0) == 0 else {throw StorageCheck.error(errno)}
        var published = false
        defer {
            if !published, fstatat(fd,tmp,&s,AT_SYMLINK_NOFOLLOW) == 0, Fact(s).key == source.key {
                unlinkat(fd,tmp,0)
            }
        }
        let backup = try publishReplacement(comparison.conflict,to:fd,path:path,name:entry.dst.lastPathComponent,
                                            temp:tmp,gate:gate,prepare:prepare) {
            try validateSource()
            guard fstatat(fd,tmp,&s,AT_SYMLINK_NOFOLLOW) == 0, CopyStamp(s) == source else {throw Failure("来源已变化")}
        }
        published = true
        guard let a = fact(entry.src), let b = fact(entry.dst), a.key == source.key, a.confirmedLink(b) else {
            throw Failure("已写入，身份或链接数异常，请核验")
        }
        return backup
    }
}
