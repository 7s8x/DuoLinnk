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
                     prepare:(String,ConversionIntent)throws->Void) throws -> String {
        let source = comparison.source
        guard comparison.equal, let expectedHash = comparison.conflict.targetHash, source.key == entry.key, entry.result == "同名冲突",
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
                                            temp:tmp,gate:gate,prepare:{ backup in
            try prepare(backup,ConversionIntent(parent:parent,original:comparison.conflict.target,
                                                digest:expectedHash,stage:tmp))
        }) {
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

// Keep the large, rare journal payload out of each ordinary entry.
final class ConversionIntent:Codable, Sendable {
    init(parent:Key,original:CopyStamp,digest:Data,stage:String,restoredAt:Date? = nil) {
        self.parent = parent
        self.original = original
        self.digest = digest
        self.stage = stage
        self.restoredAt = restoredAt
    }
    let parent:Key
    let original:CopyStamp
    let digest:Data
    let stage:String
    let restoredAt:Date?
}

enum ConversionState:String {
    case restored = "原件已恢复"
    case untouched = "原件仍在目标位置"
    case missing = "目标缺失，可恢复原件"
    case complete = "转换完成，备份已保留"
    case review = "请手动核对目标与备份"
}

extension Job {
    var resumable:Bool { status == "中断" || status == "已取消" }
    var conversionRecords:[Entry] { entries.filter { $0.linkBackup != nil && !$0.linked } }
    var pendingConversions:[Entry] { conversionRecords.filter { $0.conversion?.restoredAt == nil } }

    func recordingRestore(_ row:Entry) -> Job {
        var updated = self
        guard let i = entries.firstIndex(where:{$0.dst == row.dst}), let intent = row.conversion else {return self}
        updated.entries[i].conversion = ConversionIntent(parent:intent.parent,original:intent.original,
            digest:intent.digest,stage:intent.stage,restoredAt:Date())
        updated.entries[i].result = "原件已恢复"
        updated.entries[i].check = ""
        updated.verified = nil
        updated.changes = nil
        return updated
    }
}

extension Engine {
    // Snapshot is advisory. Restore repeats identity, digest and directory checks.
    func conversionState(_ e:Entry, job:Job) -> ConversionState {
        let parent = e.dst.deletingLastPathComponent()
        guard let intent = e.conversion, let path = e.linkBackup,
              fact(job.dest)?.key == job.destKey, volume(job.dest) == job.volumeID,
              fact(parent)?.key == intent.parent else {return .review}
        if intent.restoredAt != nil {return .restored}
        let backup = URL(fileURLWithPath:path)
        guard backup.deletingLastPathComponent().path == parent.path else {return .review}
        var s = stat()
        if lstat(path,&s) != 0 {
            return errno == ENOENT && fact(e.dst)?.key == intent.original.key ? .untouched : .review
        }
        guard Fact(s).file, !Fact(s).cloud, CopyStamp(s) == intent.original else {return .review}
        guard let target = fact(e.dst) else {return errno == ENOENT ? .missing : .review}
        if target.key == e.key, let src = fact(e.src), src.confirmedLink(target) {return .complete}
        return .review
    }

    func restoreOriginal(_ entry:Entry, job:Job) throws {
        guard let journal = entry.conversion, let path = entry.linkBackup,
              conversionState(entry,job:job) == .missing else {throw Failure("请手动核对目标与备份")}
        let folder = entry.dst.deletingLastPathComponent()
        let fd = try directory(folder,dev:job.destKey.dev)
        defer {close(fd)}
        let backup = URL(fileURLWithPath:path).lastPathComponent
        let original = openat(fd,backup,O_RDONLY|O_NOFOLLOW|O_NONBLOCK)
        guard original >= 0 else {throw Failure("目标已变化")}
        defer {close(original)}
        var s = stat()
        guard fstat(original,&s) == 0, Fact(s).file, !Fact(s).cloud, CopyStamp(s) == journal.original,
              try digest(original,journal.original.bytes,CopyGate()) == journal.digest else {throw Failure("目标已变化")}
        try Task.checkCancellation()
        guard conversionState(entry,job:job) == .missing,
              fstat(fd,&s) == 0, Fact(s).key == journal.parent,
              fstatat(fd,backup,&s,AT_SYMLINK_NOFOLLOW) == 0, CopyStamp(s) == journal.original,
              renameatx_np(fd,backup,fd,entry.dst.lastPathComponent,UInt32(RENAME_EXCL)) == 0,
              fact(entry.dst)?.key == journal.original.key else {throw Failure("请手动核对目标与备份")}
    }

    // Build 20 consumed the backup on restore but left the intent open. Only
    // accept a later conversion if both the current link and original survive.
    func laterBackup(_ row:Entry, job:Job, history:[Job]) -> URL? {
        guard let intent = row.conversion, let old = row.linkBackup,
              fact(job.dest)?.key == job.destKey, volume(job.dest) == job.volumeID,
              fact(row.dst.deletingLastPathComponent())?.key == intent.parent,
              fact(URL(fileURLWithPath:old)) == nil, errno == ENOENT,
              let source = fact(row.src), source.key == row.key,
              let target = fact(row.dst), source.confirmedLink(target) else {return nil}
        for next in history where next.date > job.date && next.destKey == job.destKey && next.volumeID == job.volumeID {
            for item in next.entries where item.linked && item.key == row.key && item.dst == row.dst && item.src == row.src {
                guard let path = item.linkBackup, path != old else {continue}
                let url = URL(fileURLWithPath:path)
                guard url.deletingLastPathComponent().path == row.dst.deletingLastPathComponent().path,
                      (try? checkedHash(url,stamp:intent.original,gate:CopyGate())) == intent.digest else {continue}
                return url
            }
        }
        return nil
    }

    func temporaryLink(_ row:Entry, job:Job) -> URL? {
        let parent = row.dst.deletingLastPathComponent()
        guard let intent = row.conversion, let key = row.key,
              let uuid = UUID(uuidString:String(intent.stage.suffix(36))),
              intent.stage == ".duolinnk-link-" + uuid.uuidString,
              fact(job.dest)?.key == job.destKey, volume(job.dest) == job.volumeID,
              let fd = try? directory(parent,dev:job.destKey.dev) else {return nil}
        defer {close(fd)}
        let stage = parent.appendingPathComponent(intent.stage)
        var s = stat()
        guard stage.path != row.src.path, stage.path != row.dst.path,
              fstat(fd,&s) == 0, Fact(s).key == intent.parent,
              fstatat(fd,intent.stage,&s,AT_SYMLINK_NOFOLLOW) == 0, Fact(s).key == key,
              let source = fact(row.src), source.confirmedLink(Fact(s)),
              fact(stage)?.key == key else {return nil}
        return stage
    }

    func recycleTemporary(_ row:Entry, job:Job, expected:URL, history:[Job],
                          move:(URL)throws->Void = {try FileManager.default.trashItem(at:$0,resultingItemURL:nil)}) throws {
        let state = conversionState(row,job:job)
        guard state != .missing,
              state != .review || laterBackup(row,job:job,history:history) != nil,
              temporaryLink(row,job:job) == expected else {throw Failure("临时链接已变化或转换尚未处理")}
        try Task.checkCancellation()
        try move(expected)
    }

    func continuationPlan(_ old:Job, history:[Job] = []) throws -> Job {
        guard old.resumable, fact(old.dest)?.key == old.destKey, volume(old.dest) == old.volumeID else {
            throw Failure("目标卷已变化")
        }
        for row in old.pendingConversions {
            switch conversionState(row,job:old) {
            case .complete,.untouched: break
            case .restored: break
            case .review where laterBackup(row,job:old,history:history) != nil: break
            default: throw Failure("请先处理未完成的转换")
            }
        }
        let fresh = try plan(old.sources,old.dest,skipHidden:old.skipHidden == true)
        guard fresh.destKey == old.destKey, fresh.volumeID == old.volumeID else {throw Failure("目标卷已变化")}
        var prior = [String:Int](minimumCapacity:old.entries.count)
        for i in old.entries.indices { prior[old.entries[i].dst.path] = i }
        for row in fresh.entries {
            try Task.checkCancellation()
            guard let index = prior[row.dst.path] else {throw Failure("来源清单已变化，请新建任务")}
            let before = old.entries[index]
            guard before.src.path == row.src.path,
                  before.key == row.key, before.dir == row.dir else { throw Failure("来源清单已变化，请新建任务") }
            if let expected = before.targetDirectoryKey, row.targetDirectoryKey != expected {throw Failure("目标目录已变化")}
            if before.linkBackup != nil && before.conversion?.restoredAt == nil && row.result == "待创建" {throw Failure("请先处理未完成的转换")}
        }
        guard fresh.entries.count == prior.count else {throw Failure("来源清单已变化，请新建任务")}
        return fresh
    }
}
