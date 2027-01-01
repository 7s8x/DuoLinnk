import Foundation
import SQLite3
import CryptoKit
import Darwin

struct TransferRecord: Codable, Identifiable {
    let id: UUID
    let title: String
    let date: Date
    let total: Int
    let skipped: Int
    let verify: Bool
    var status = "复制中断"
    var detail = ""
    var retries = 0
    var verified = 0
    var checkedAt:Date?
    var checkedCount:Int?
    var checkedIssues:Int?
    init(_ p:CopyPlan) {
        id = p.id
        title = p.title
        date = Date()
        total = p.count
        skipped = p.skipped
        verify = p.verify
    }
}

struct PartialCopy: Codable {
    let name:String
    let key:Key
    let parent:Key
    let length:Int64
    let digest:Data
}

struct TransferEvent: Codable {
    var partial:PartialCopy?
    var folder:Key?
    var hash:Data?
    var completed = false
    var failure:String?
    var attempts = 0
    var baseline:CopyBaseline?
    var backup:String?
    var pendingBackup:String?
    var residue:String?
}

// A task's immutable manifest is written once. Each file has its own durable checkpoint.
final class TransferStore {
    static var location:URL { URL.applicationSupportDirectory.appending(path:"DuoLink/copies.sqlite") }
    private let db:OpaquePointer
    init(_ url:URL = location) throws {
        try FileManager.default.createDirectory(at:url.deletingLastPathComponent(),withIntermediateDirectories:true)
        var handle:OpaquePointer?
        guard sqlite3_open_v2(url.path,&handle,SQLITE_OPEN_CREATE|SQLITE_OPEN_READWRITE|SQLITE_OPEN_FULLMUTEX,nil) == SQLITE_OK,
              let handle else { sqlite3_close(handle); throw Failure("复制历史不可用") }
        db = handle
        sqlite3_busy_timeout(db,3000)
        let schema = """
        PRAGMA synchronous=FULL;
        CREATE TABLE IF NOT EXISTS transfers(id TEXT PRIMARY KEY, summary BLOB NOT NULL, manifest BLOB NOT NULL);
        CREATE TABLE IF NOT EXISTS events(id TEXT, path TEXT, value BLOB NOT NULL, PRIMARY KEY(id,path));
        CREATE INDEX IF NOT EXISTS events_by_path ON events(path);
        """
        guard sqlite3_exec(db,schema,nil,nil,nil) == SQLITE_OK else {throw Failure("复制历史不可用")}
    }
    deinit {sqlite3_close(db)}
    private func sql(_ query:String, _ strings:[String] = [], _ data:[Data] = [], row:((OpaquePointer)throws->Void)? = nil) throws {
        var stmt:OpaquePointer?
        defer {sqlite3_finalize(stmt)}
        let failure = Failure("复制历史读写失败")
        guard sqlite3_prepare_v2(db,query,-1,&stmt,nil) == SQLITE_OK, let stmt else {throw failure}
        let transient = unsafeBitCast(-1,to:sqlite3_destructor_type.self)
        for (i,str) in strings.enumerated() {
            guard sqlite3_bind_text(stmt,Int32(i+1),str,-1,transient) == SQLITE_OK else {throw failure}
        }
        for (i,blob) in data.enumerated() {
            let rc = blob.withUnsafeBytes {sqlite3_bind_blob(stmt,Int32(i+strings.count+1),$0.baseAddress,Int32($0.count),transient)}
            guard rc == SQLITE_OK else {throw failure}
        }
        while true {
            switch sqlite3_step(stmt) {
            case SQLITE_DONE:return
            case SQLITE_ROW:try row?(stmt)
            default:throw failure
            }
        }
    }
    private func decode<T:Decodable>(_ stmt:OpaquePointer,_ type:T.Type) throws -> T {
        guard let ptr = sqlite3_column_blob(stmt,0) else {throw Failure("复制历史不可用")}
        return try JSONDecoder().decode(type,from:Data(bytes:ptr,count:Int(sqlite3_column_bytes(stmt,0))))
    }
    func start(_ p:CopyPlan) throws {
        try sql("INSERT INTO transfers VALUES(?,?,?)",[p.id.uuidString],[try JSONEncoder().encode(TransferRecord(p)),try JSONEncoder().encode(p)])
    }
    func save(_ record:TransferRecord) throws {
        try sql("UPDATE transfers SET summary=?2 WHERE id=?1",[record.id.uuidString],[try JSONEncoder().encode(record)])
    }
    func list() throws -> [TransferRecord] { try listing().records }
    func listing() throws -> (records:[TransferRecord],damaged:Int) {
        var damaged = 0
        var rows = [TransferRecord]()
        try sql("SELECT summary,id FROM transfers ORDER BY rowid DESC") { stmt in
            guard let row = try? self.decode(stmt,TransferRecord.self),
                  let raw = sqlite3_column_text(stmt,1), String(cString:raw) == row.id.uuidString else {
                damaged += 1
                return
            }
            rows.append(row)
        }
        return (rows,damaged)
    }
    func plan(_ id:UUID) throws -> CopyPlan {
        var p:CopyPlan?
        try sql("SELECT manifest FROM transfers WHERE id=?",[id.uuidString]) {p = try self.decode($0,CopyPlan.self)}
        guard let p, p.id == id, !p.sources.isEmpty else {throw Failure("复制历史不可用")}
        return p
    }
    func save(_ event:TransferEvent, _ id:UUID, _ url:URL) throws {
        try sql("INSERT OR REPLACE INTO events VALUES(?,?,?)",[id.uuidString,url.path],[try JSONEncoder().encode(event)])
    }
    func events(_ id:UUID) throws -> [String:TransferEvent] {
        var values = [String:TransferEvent]()
        try sql("SELECT value,path FROM events WHERE id=?",[id.uuidString]) {stmt in
            guard let name = sqlite3_column_text(stmt,1) else {throw Failure("复制历史不可用")}
            values[String(cString:name)] = try self.decode(stmt,TransferEvent.self)
        }
        return values
    }
    func baseline(_ source:URL,_ destination:URL) throws -> CopyBaseline? {
        var last:TransferEvent?
        try sql("SELECT value FROM events WHERE path=? ORDER BY rowid DESC LIMIT 1",[destination.path]) {
            last = try self.decode($0,TransferEvent.self)
        }
        guard let e = last, e.completed, e.failure == nil, e.baseline?.source == source.path else {return nil}
        return e.baseline
    }
    func forget(_ id:UUID) throws {
        try sql("BEGIN IMMEDIATE")
        do {
            try sql("DELETE FROM events WHERE id=?",[id.uuidString])
            try sql("DELETE FROM transfers WHERE id=?",[id.uuidString])
            try sql("COMMIT")
        } catch {try? sql("ROLLBACK"); throw error}
    }
}

struct CopyIOError:LocalizedError {
    let code:Int32
    let name:String
    init(_ name:String,code:Int32 = errno) {self.name = name; self.code = code}
    var errorDescription:String? {name+" · "+String(cString:strerror(code))}
    var transient:Bool {
        [ETIMEDOUT,EAGAIN,ECONNRESET,ECONNABORTED,ENETDOWN,ENETUNREACH,ENOTCONN,EHOSTUNREACH,EBUSY].contains(code)
    }
}

func withCopyRetry<T>(limit:Int, gate:CopyGate, retry:(Int)->Void, operation:() throws -> T) throws -> T {
    var attempt = 0
    while true {
        try gate.checkpoint()
        do { return try operation() }
        catch let e as CopyIOError where e.transient && attempt < limit {
            attempt += 1
            retry(attempt)
            for _ in 0..<(10*attempt) {
                try gate.checkpoint()
                Thread.sleep(forTimeInterval:0.1)
            }
        }
    }
}

// Use pread so verification never changes the file position of a pending transfer.
func copyHash(_ fd:Int32, length:Int64, gate:CopyGate, report:(Int64)->Void = {_ in}) throws -> SHA256 {
    var hash = SHA256(), offset:Int64 = 0
    let buffer = UnsafeMutableRawPointer.allocate(byteCount:1<<20,alignment:16)
    defer {buffer.deallocate()}
    while offset < length {
        try gate.checkpoint()
        let n = pread(fd,buffer,Int(min(1<<20,length-offset)),offset)
        if n < 0 && errno == EINTR {continue}
        if n < 0 {throw CopyIOError("读取失败")}
        guard n > 0 else {throw Failure("文件长度已变化")}
        hash.update(bufferPointer:UnsafeRawBufferPointer(start:buffer,count:n))
        offset += Int64(n)
        report(offset)
    }
    return hash
}

func digest(_ fd:Int32, _ length:Int64, _ gate:CopyGate) throws -> Data {
    Data(try copyHash(fd,length:length,gate:gate).finalize())
}

struct CopyReview {
    var plan:CopyPlan
    var events:[String:TransferEvent]
    var states = [String:String]()
    var eligible = Set<String>()
    var retryable = Set<String>()
    var directories = [String:CopyItem]()
    var order = [String]()
    var resumed = [String:Int64]()

    func selection(_ selected:Set<String>) throws -> CopyPlan {
        guard !selected.isEmpty, selected.isSubset(of:eligible) else {throw Failure("请重新核验")}
        var subset = plan
        subset.recovery = true
        subset.items = []
        subset.count = 0
        subset.folders = 0
        subset.clones = 0
        subset.skipped = 0
        subset.size = 0
        subset.writes = 0
        subset.savedBytes = 0
        var wanted = selected
        for key in selected {
            var parent = URL(fileURLWithPath:key).deletingLastPathComponent()
            while parent.path != plan.dest.path {
                guard parent.path != "/", directories[parent.path] != nil else {throw Failure("目标目录已变化")}
                if !wanted.insert(parent.path).inserted {break}
                parent = parent.deletingLastPathComponent()
            }
        }
        for original in plan.items where wanted.contains(original.entry.dst.path) {
            let path = original.entry.dst.path
            if let dir = directories[path] {
                subset.items.append(dir)
                if dir.status == "目录" {subset.folders += 1}
            } else if let stamp = original.stamp, original.method != nil {
                var missing = original
                missing.conflict = nil // Recovery never inherits permission to replace.
                subset.items.append(missing)
                subset.count += 1
                subset.size += stamp.bytes
                if original.method == .clone {subset.clones += 1} else {subset.writes += stamp.bytes}
                subset.savedBytes += resumed[path] ?? 0
            }
        }
        guard subset.ready else {throw Failure("请重新核验")}
        return subset
    }
}

extension Engine {
    func checkedHash(_ url:URL, stamp:CopyStamp, gate:CopyGate) throws -> Data {
        let fd = open(url.path,O_RDONLY|O_NOFOLLOW_ANY|O_NONBLOCK)
        guard fd >= 0 else {throw CopyIOError(url.path)}
        defer {close(fd)}
        var s = stat()
        guard fstat(fd,&s) == 0, Fact(s).file, !Fact(s).cloud, CopyStamp(s) == stamp else {throw Failure("文件已变化")}
        let hash = try digest(fd,stamp.bytes,gate)
        guard fstat(fd,&s) == 0, CopyStamp(s) == stamp, fact(url)?.key == stamp.key else {throw Failure("文件已变化")}
        return hash
    }

    func reviewCopy(_ id:UUID, store:TransferStore, strict:Bool) throws -> CopyReview {
        let p = try store.plan(id)
        guard let root = fact(p.dest), root.dir, root.key == p.root, !root.cloud, volume(p.dest) == p.volumeID else {throw Failure("目标卷已变化")}
        close(try directory(p.dest,dev:p.root.dev))
        let events = try store.events(id)
        var review = CopyReview(plan:p,events:events)
        let gate = CopyGate()
        var safeParents:Set<String> = [p.dest.path]
        for item in p.items {
            try Task.checkCancellation()
            let e = item.entry, path = e.dst.path
            review.order.append(path)
            if item.skipped {review.states[path] = item.status; continue}
            guard inside(e.dst,p.dest), safeParents.contains(e.dst.deletingLastPathComponent().path) else {
                review.states[path] = "上级目录冲突"; continue
            }
            let event = events[path]
            var target = stat()
            let exists = lstat(path,&target) == 0
            guard exists || errno == ENOENT else {review.states[path] = "路径不可用"; continue}
            if let proposed = event?.pendingBackup, let conflict = item.conflict {
                let backup = URL(fileURLWithPath:proposed)
                var saved = stat()
                let leaf = backup.lastPathComponent
                if backup.deletingLastPathComponent().path == e.dst.deletingLastPathComponent().path,
                   leaf.hasPrefix("DuoLinnk-"), leaf.hasSuffix(".backup"),
                   UUID(uuidString:String(leaf.dropFirst(9).dropLast(7))) != nil,
                   lstat(proposed,&saved) == 0, Fact(saved).file, CopyStamp(saved) == conflict.target {
                    review.events[path]?.backup = proposed
                } else {
                    review.states[path] = "替换未确认，请检查原件"
                    continue
                }
                if !exists {review.states[path] = "替换未确认，请检查原件"; continue}
            }
            if e.dir {
                var dir = item
                if let key = e.key, fact(e.src)?.key != key {review.states[path] = "来源已变化";continue}
                if exists {
                    guard Fact(target).dir, !Fact(target).cloud, target.st_dev == p.root.dev,
                          Fact(target).key == (event?.folder ?? e.targetDirectoryKey) else {
                        review.states[path] = "目标目录已变化";continue
                    }
                    dir.entry.targetDirectoryKey = Fact(target).key
                    dir.status = "合并"
                } else {
                    dir.status = "目录"
                    dir.entry.targetDirectoryKey = nil
                    review.eligible.insert(path)
                }
                safeParents.insert(path)
                review.directories[path] = dir
                review.states[path] = exists ? "目录" : "目录缺失"
                continue
            }
            var source = stat()
            guard let stamp = item.stamp, lstat(e.src.path,&source) == 0, Fact(source).file, !Fact(source).cloud,
                  CopyStamp(source) == stamp else {review.states[path] = "来源已变化";continue}
            if !exists {
                if let cp = event?.partial {
                    let temporary = e.dst.deletingLastPathComponent().appendingPathComponent(cp.name)
                    guard !cp.name.contains("/"), cp.name.hasPrefix(".duolinnk-"), cp.name.hasSuffix(".partial"),
                          cp.parent == fact(e.dst.deletingLastPathComponent())?.key,
                          let f = fact(temporary), f.file, !f.cloud, f.count == 1, f.key == cp.key, f.size >= cp.length else {
                        review.states[path] = "续传文件不匹配"; continue
                    }
                    review.resumed[path] = cp.length
                    review.states[path] = "续传前校验"
                } else {
                    review.states[path] = event?.failure != nil ? "上次失败" : "目标缺失"
                }
                review.eligible.insert(path)
                if event?.failure != nil {review.retryable.insert(path)}
                continue
            }
            guard Fact(target).file, !Fact(target).cloud, Fact(target).key != stamp.key, target.st_size == stamp.bytes else {
                review.states[path] = "目标冲突";continue
            }
            guard strict else {review.states[path] = "大小相同，未校验";continue}
            do {
                let a = try checkedHash(e.src,stamp:stamp,gate:gate)
                let b = try checkedHash(e.dst,stamp:CopyStamp(target),gate:gate)
                review.states[path] = event?.hash != nil && a != event?.hash ? "来源已变化" : a == b ? "校验通过" : "SHA-256 校验失败"
            } catch is CancellationError {throw CancellationError()}
            catch {review.states[path] = error.localizedDescription}
        }
        try Task.checkCancellation()
        return review
    }
}
