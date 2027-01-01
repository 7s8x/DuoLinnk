import Foundation
import Darwin

struct CopyOptions: Codable {
    var incremental = false
    var strict = false
    var rsyncPath:String?
}

struct CopyBaseline: Codable {
    let source:String
    let input:CopyStamp
    let output:CopyStamp
    let hash:Data?
}

struct CopyConflict: Codable {
    let target:CopyStamp
    let links:Int
    let method:CopyMethod?
    let changedSeconds:Int64
    let changedNanos:Int64
    let sourceHash:Data?
    let targetHash:Data?
    let classification:String
    var replace = false
}

extension CopyStamp {
    func sameTime(_ other:Self) -> Bool { seconds == other.seconds && nanos == other.nanos }
    func newer(_ other:Self) -> Bool { seconds == other.seconds ? nanos > other.nanos : seconds > other.seconds }
}

enum CopyPolicy {
    static func classify(source:CopyStamp,target:CopyStamp,hashes:(Data,Data)?,baseline:CopyBaseline?,incremental:Bool) -> String {
        if let hashes, hashes.0 == hashes.1 {return "内容相同"}
        if let baseline {
            let a:Bool, b:Bool
            if let hashes, let previous = baseline.hash {
                a = hashes.0 != previous
                b = hashes.1 != previous
            } else {
                a = baseline.input != source
                b = baseline.output != target
            }
            if a && b {return "双方已更改"}
            if a {return "仅来源更改"}
            if b {return "仅目标更改"}
            if incremental && hashes == nil {return "疑似相同"}
        }
        if source.sameTime(target) {
            if source.bytes != target.bytes {return "同时间大小不同"}
            if hashes != nil {return "同属性内容不同"}
            return incremental ? "疑似相同" : "同名同属性"
        }
        return source.newer(target) ? "来源较新" : "目标较新"
    }

    static func method(_ mode:CopyMode, clone:Bool, size:Int64, network:Bool, rsync:Bool) -> CopyMethod? {
        if rsync {return mode == .smart ? .rsync : nil}
        if network {
            if mode == .clone {return nil}
            if size >= 8*1024*1024 {return .stream}
        }
        return Engine.copyMethod(mode:mode,cloneAvailable:clone && !network,size:size)
    }

    static func network(_ volume:StorageCheck) -> Bool {
        volume.local == false || volume.format.lowercased().contains("smb")
    }
}

extension CopyPlan {
    var replacements:[CopyItem] {items.filter{$0.conflict?.replace == true}}

    mutating func selectReplacements(_ selected:Set<String>) {
        for i in items.indices {
            guard var conflict = items[i].conflict, let method = conflict.method, let stamp = items[i].stamp else {continue}
            let chosen = selected.contains(items[i].entry.dst.path)
            guard chosen != conflict.replace else {continue}
            conflict.replace = chosen
            items[i].conflict = conflict
            items[i].method = chosen ? method : nil
            items[i].status = chosen ? "备份后替换" : conflict.classification
            let factor = chosen ? 1 : -1
            count += factor
            skipped -= factor
            size += Int64(factor)*stamp.bytes
            if method == .clone {clones += factor} else {writes += Int64(factor)*stamp.bytes}
        }
        id = UUID()
        hasStreams = items.contains{$0.method == .stream && $0.conflict == nil}
        if blocked == "目标空间不足" {blocked = nil}
        if !fits(free) {blocked = "目标空间不足"}
    }
}

extension Engine {
    func classifyCopy(_ entry:Entry, source:CopyStamp, method:CopyMethod?, options:CopyOptions,
                      history:TransferStore?, root:Key) throws -> CopyConflict {
        var st = stat()
        guard lstat(entry.dst.path,&st) == 0, Fact(st).file, !Fact(st).cloud,
              st.st_dev == root.dev, Fact(st).key != source.key else {throw Failure("目标已变化")}
        let target = CopyStamp(st)
        let baseline = options.incremental ? try history?.baseline(entry.src,entry.dst) : nil
        var hashes:(Data,Data)?
        if options.incremental && options.strict {
            let gate = CopyGate()
            hashes = try (checkedHash(entry.src,stamp:source,gate:gate),checkedHash(entry.dst,stamp:target,gate:gate))
        }
        let label = CopyPolicy.classify(source:source,target:target,hashes:hashes,baseline:baseline,incremental:options.incremental)
        let allow = !["内容相同","疑似相同"].contains(label)
        return CopyConflict(target:target,links:Int(st.st_nlink),method:allow ? method:nil,
                            changedSeconds:Int64(st.st_ctimespec.tv_sec),changedNanos:Int64(st.st_ctimespec.tv_nsec),
                            sourceHash:hashes?.0,targetHash:hashes?.1,classification:label)
    }

    // Keep the displaced file as a separate backup. Both renames are no-clobber,
    // including rollback when another writer wins the destination name.
    func publishReplacement(_ conflict:CopyConflict, to fd:Int32, path:URL, name:String,
                            temp:String, tempParent:Int32? = nil, gate:CopyGate,
                            prepare:(String) throws -> Void = {_ in}, validate:() throws -> Void) throws -> String {
        let old = openat(fd,name,O_RDONLY|O_NOFOLLOW|O_NONBLOCK)
        guard old >= 0 else {throw Failure("目标已变化")}
        defer {close(old)}
        func matches(_ leaf:String) -> Bool {
            var s = stat()
            return fstatat(fd,leaf,&s,AT_SYMLINK_NOFOLLOW) == 0 && Fact(s).file && !Fact(s).cloud
                && (leaf != name || (Int64(s.st_ctimespec.tv_sec) == conflict.changedSeconds && Int64(s.st_ctimespec.tv_nsec) == conflict.changedNanos))
                && CopyStamp(s) == conflict.target && Int(s.st_nlink) == conflict.links
        }
        var info = stat()
        guard matches(name), fstat(old,&info) == 0, CopyStamp(info) == conflict.target else {throw Failure("目标已变化")}
        if let expected = conflict.targetHash, try digest(old,conflict.target.bytes,gate) != expected {throw Failure("目标已变化")}
        try gate.checkpoint()
        try validate()
        let backup = "DuoLinnk-" + UUID().uuidString + ".backup"
        try prepare(path.appendingPathComponent(backup).path)
        try gate.checkpoint()
        try validate()
        guard matches(name), renameatx_np(fd,name,fd,backup,UInt32(RENAME_EXCL)) == 0 else {throw Failure("无法安全备份，已停止替换")}
        guard matches(backup), renameatx_np(tempParent ?? fd,temp,fd,name,UInt32(RENAME_EXCL)) == 0 else {
            if renameatx_np(fd,backup,fd,name,UInt32(RENAME_EXCL)) != 0 {
                throw Failure("替换中断，原文件保留于 · "+path.appendingPathComponent(backup).path)
            }
            throw Failure("替换中断，已还原")
        }
        return path.appendingPathComponent(backup).path
    }
}
