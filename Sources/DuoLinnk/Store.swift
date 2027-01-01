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
        guard sqlite3_exec(db,"CREATE TABLE IF NOT EXISTS jobs(id TEXT PRIMARY KEY, data BLOB NOT NULL)",nil,nil,nil)==SQLITE_OK,
              sqlite3_prepare_v2(db,sql,-1,&stmt,nil)==SQLITE_OK else { throw Failure(String(cString:sqlite3_errmsg(db))) }
        if let data {
            _ = data.withUnsafeBytes { sqlite3_bind_blob(stmt,1,$0.baseAddress,Int32(data.count),unsafeBitCast(-1,to:sqlite3_destructor_type.self)) }
        }
        var jobs = [Job]()
        while true {
            switch sqlite3_step(stmt) {
            case SQLITE_DONE: return jobs
            case SQLITE_ROW:
                guard let bytes = sqlite3_column_blob(stmt,0),
                      let job = try? JSONDecoder().decode(Job.self,from:Data(bytes:bytes,count:Int(sqlite3_column_bytes(stmt,0)))),
                      let id = sqlite3_column_text(stmt,1), String(cString:id) == job.id.uuidString else {
                    damaged()
                    continue
                }
                jobs.append(job)
            default: throw Failure(String(cString:sqlite3_errmsg(db)))
            }
        }
    }
    func load(damaged:()->Void = {}) throws -> [Job] {
        try run("SELECT data,id FROM jobs",damaged:damaged).sorted{$0.date > $1.date}
    }
    func save(_ j:Job) throws {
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
