import Foundation
import SQLite3

struct Store {
    var file = URL.applicationSupportDirectory.appending(path:"DuoLink/tasks.sqlite")
    private func run(_ sql:String, data:Data? = nil, damaged:()->Void = {}) throws -> [Job] {
        try FileManager.default.createDirectory(at:file.deletingLastPathComponent(),withIntermediateDirectories:true)
        var db:OpaquePointer?, stmt:OpaquePointer?
        defer { sqlite3_finalize(stmt); sqlite3_close(db) }
        guard sqlite3_open(file.path,&db)==SQLITE_OK else { throw Failure("历史数据库打开失败") }
        sqlite3_busy_timeout(db,3000)
        guard sqlite3_exec(db,"""
            CREATE TABLE IF NOT EXISTS jobs(id TEXT PRIMARY KEY, data BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS link_delta(seq INTEGER PRIMARY KEY,id TEXT NOT NULL,start INTEGER NOT NULL,data BLOB NOT NULL);
            CREATE INDEX IF NOT EXISTS link_delta_job ON link_delta(id,seq);
            CREATE TRIGGER IF NOT EXISTS clear_link_delta AFTER INSERT ON jobs BEGIN DELETE FROM link_delta WHERE id=NEW.id; END;
            CREATE TRIGGER IF NOT EXISTS forget_link_delta AFTER DELETE ON jobs BEGIN DELETE FROM link_delta WHERE id=OLD.id; END;
            """,nil,nil,nil)==SQLITE_OK,
              sqlite3_prepare_v2(db,sql,-1,&stmt,nil)==SQLITE_OK else { throw Failure(String(cString:sqlite3_errmsg(db))) }
        if let data {
            _ = data.withUnsafeBytes { sqlite3_bind_blob(stmt,1,$0.baseAddress,Int32(data.count),unsafeBitCast(-1,to:sqlite3_destructor_type.self)) }
        }
        var jobs = [Job]()
        var current:String?
        var invalid = false
        while true {
            switch sqlite3_step(stmt) {
            case SQLITE_DONE: return jobs
            case SQLITE_ROW:
                guard let rawID = sqlite3_column_text(stmt,1) else { damaged(); continue }
                let id = String(cString:rawID)
                if id == current {
                    if invalid { continue }
                    let start = Int(sqlite3_column_int64(stmt,2))
                    let index = jobs.count-1
                    guard start >= 0, start < jobs[index].entries.count,
                          let blob = sqlite3_column_blob(stmt,3),
                          let rows = try? JSONDecoder().decode([Entry].self, from:Data(bytes:blob,count:Int(sqlite3_column_bytes(stmt,3)))),
                          !rows.isEmpty, rows.count <= jobs[index].entries.count-start,
                          rows.enumerated().allSatisfy({ offset, row in
                              let original = jobs[index].entries[start+offset]
                              return original.dst == row.dst && original.src == row.src && original.key == row.key
                          }) else {
                        jobs.removeLast()
                        invalid = true
                        damaged()
                        continue
                    }
                    jobs[index].entries.replaceSubrange(start..<(start+rows.count),with:rows)
                    continue
                }
                current = id
                invalid = false
                guard let bytes = sqlite3_column_blob(stmt,0),
                      let job = try? JSONDecoder().decode(Job.self,from:Data(bytes:bytes,count:Int(sqlite3_column_bytes(stmt,0)))),
                      job.checkpoint == nil, id == job.id.uuidString else {
                    invalid = true
                    damaged()
                    continue
                }
                jobs.append(job)
            default: throw Failure(String(cString:sqlite3_errmsg(db)))
            }
        }
    }
    func load(damaged:()->Void = {}) throws -> [Job] {
        try run("""
            SELECT data,id,-1,NULL,0 FROM jobs
            UNION ALL SELECT NULL,id,start,data,seq FROM link_delta WHERE id IN (SELECT id FROM jobs)
            ORDER BY 2, 5
            """,damaged:damaged).sorted{$0.date > $1.date}
    }
    func save(_ j:Job) throws {
        if let span = j.checkpoint {
            guard !span.isEmpty, span.lowerBound >= 0, span.upperBound <= j.entries.count else {throw Failure("明细路径无效")}
            let data = try JSONEncoder().encode(Array(j.entries[span]))
            _ = try run("INSERT INTO link_delta(id,start,data) VALUES ((SELECT id FROM jobs WHERE id='\(j.id.uuidString)'),\(span.lowerBound),?)",data:data)
            return
        }
        _ = try run("INSERT OR REPLACE INTO jobs VALUES ('\(j.id.uuidString)',?)",data:JSONEncoder().encode(j))
    }
    func forget(_ id:UUID) throws { _ = try run("DELETE FROM jobs WHERE id='\(id.uuidString)'") }
}

func csv(_ hits:[Hit],scope:String,date:Date,ui:AppText = .chinese) -> String {
    func cell(_ value:String) -> String {
        let danger = value.trimmingCharacters(in:.whitespacesAndNewlines).first.map{"=+-@".contains($0)} ?? false
        return "\"" + (danger ? "'" : "") + value.replacingOccurrences(of:"\"",with:"\"\"") + "\""
    }
    var rows = ["\u{FEFF}" + ui("组号,文件名,已确认路径,链接总数,已定位数,状态,范围,扫描时间")]
    let time = date.ISO8601Format()
    for (i,h) in hits.enumerated() {
        if Task.isCancelled {break}
        for u in h.paths {
            let fields = [String(i+1),u.lastPathComponent,u.path,String(h.count),String(h.count==0 ? 0:h.paths.count),ui.message(h.state),scope,time]
            rows.append(fields.map(cell).joined(separator:","))
        }
    }
    return rows.joined(separator:"\r\n")
}

extension Store {
    // Import and expiry use one transaction. A failed batch changes no records.
    func batch(insert jobs:[Job] = [], forget ids:[UUID] = []) throws {
        _ = try run("SELECT data FROM jobs LIMIT 0")
        var db:OpaquePointer?
        defer {sqlite3_close(db)}
        guard sqlite3_open(file.path,&db) == SQLITE_OK else {throw Failure("无法打开历史库")}
        sqlite3_busy_timeout(db,3000)
        func exec(_ sql:String) throws {
            guard sqlite3_exec(db,sql,nil,nil,nil) == SQLITE_OK else {throw Failure(String(cString:sqlite3_errmsg(db)))}
        }
        try exec("BEGIN IMMEDIATE")
        do {
            for id in ids {try exec("DELETE FROM jobs WHERE id='\(id.uuidString)'")}
            for j in jobs {
                var stmt:OpaquePointer?
                defer {sqlite3_finalize(stmt)}
                let data = try JSONEncoder().encode(j)
                let sql = "INSERT INTO jobs VALUES ('\(j.id.uuidString)',?)"
                guard sqlite3_prepare_v2(db,sql,-1,&stmt,nil)==SQLITE_OK,
                      data.withUnsafeBytes({sqlite3_bind_blob(stmt,1,$0.baseAddress,Int32(data.count),unsafeBitCast(-1,to:sqlite3_destructor_type.self))}) == SQLITE_OK,
                      sqlite3_step(stmt)==SQLITE_DONE else {throw Failure("导入失败，可能存在重复任务。")}
            }
            try exec("COMMIT")
        } catch {try? exec("ROLLBACK");throw error}
    }
}
