import Foundation
import Darwin

struct StorageCheck {
    let root: URL
    let identity: Key
    let uuid: String?
    let format: String
    let local: Bool?
    let internalDisk: Bool?
    let readOnly: Bool?
    let hardLinks: Bool?
    let writable: Bool

    static func isSyncPath(_ url: URL) -> Bool {
        let path = url.standardizedFileURL.path
        return ["/Library/CloudStorage/", "/Library/Mobile Documents/"].contains { path.contains($0) }
    }

    var kind: String {
        if Self.isSyncPath(root) { return "同步目录" }
        if local == false { return "网络卷" }
        guard local == true, let internalDisk else { return "未知" }
        return internalDisk ? "内置磁盘" : "外接磁盘"
    }

    func validateDestination() throws {
        guard writable, readOnly != true else { throw Failure("目标卷只读或目录不可写") }
        if hardLinks == false && local == true && !Self.isSyncPath(root) {
            throw Failure("目标卷报告不支持硬链接，请在设置中检查存储兼容性")
        }
    }

    static func inspect(_ root: URL) throws -> Self {
        guard root.isFileURL, let f = fact(root), f.dir else {throw Failure("目录不可用，请检查挂载和访问权限")}
        guard !f.cloud else {throw Failure("目录尚未下载，已跳过")}
        // Use a fresh URL: the user may have reconnected a drive at the same path.
        let url = URL(fileURLWithPath:root.path,isDirectory:true)
        let values = try url.resourceValues(forKeys:[.volumeLocalizedFormatDescriptionKey,
            .volumeIsLocalKey,.volumeIsInternalKey,.volumeIsReadOnlyKey,.volumeSupportsHardLinksKey,.volumeUUIDStringKey])
        return Self(root:url,identity:f.key,uuid:values.volumeUUIDString,
                    format:values.volumeLocalizedFormatDescription ?? "—",local:values.volumeIsLocal,
                    internalDisk:values.volumeIsInternal,readOnly:values.volumeIsReadOnly,
                    hardLinks:values.volumeSupportsHardLinks,
                    writable:values.volumeIsReadOnly != true && access(url.path,W_OK|X_OK) == 0)
    }

    static func error(_ code: Int32) -> Failure {
        let reason: String
        switch code {
        case EXDEV: reason = "不能跨卷创建硬链接"
        case ENOTSUP, EOPNOTSUPP, ENOSYS: reason = "文件系统或共享协议不支持此操作"
        case EPERM, EACCES: reason = "访问被拒绝，请检查目录权限或同步服务限制"
        case EROFS: reason = "卷为只读"
        case ENOTCONN, ETIMEDOUT, ESTALE, ENETDOWN, EHOSTUNREACH: reason = "连接中断，请检查设备或网络挂载"
        default: reason = String(cString:strerror(code))
        }
        return Failure(reason + " (errno \(code))")
    }

    // Test only inside a newly created directory. Never reuse or remove existing paths.
    func test(folder: String) throws {
        guard folder.hasPrefix("DuoLinnk-Test-"), UUID(uuidString:String(folder.dropFirst("DuoLinnk-Test-".count))) != nil,
              !folder.contains("/"), !folder.utf8.contains(0) else {throw Failure("测试目录名称无效")}
        let fresh = try Self.inspect(root)
        guard fresh.identity == identity, fresh.uuid == uuid else {throw Failure("目录或卷已变化，请重新检查")}
        guard fresh.writable else {throw Failure("目录不可写")}
        let parent = open(root.path,O_RDONLY|O_DIRECTORY|O_NOFOLLOW_ANY)
        guard parent >= 0 else {throw Self.error(errno)}
        defer {close(parent)}
        var s = stat()
        guard fstat(parent,&s) == 0, Fact(s).key == identity, !Fact(s).cloud else {throw Failure("目录已变化")}
        guard mkdirat(parent,folder,0o700) == 0 else {throw Self.error(errno)}
        let fd = openat(parent,folder,O_RDONLY|O_DIRECTORY|O_NOFOLLOW)
        guard fd >= 0 else {throw Self.error(errno)}
        defer {close(fd)}
        guard fstat(fd,&s) == 0, s.st_dev == identity.dev, !Fact(s).cloud else {throw Failure("测试目录已变化")}
        let sample = openat(fd,"sample.txt",O_CREAT|O_EXCL|O_WRONLY|O_NOFOLLOW,0o600)
        guard sample >= 0 else {throw Self.error(errno)}
        guard close(sample) == 0 else {throw Self.error(errno)}
        func read(_ name:String) throws -> Fact {
            guard fstatat(fd,name,&s,AT_SYMLINK_NOFOLLOW) == 0 else {throw Self.error(errno)}
            return Fact(s)
        }
        let original = try read("sample.txt")
        guard original.file, !original.cloud, original.count == 1,original.key.inode != 0 else {throw Failure("样本身份或链接数异常")}
        guard linkat(fd,"sample.txt",fd,"linked.txt",0) == 0 else {throw Self.error(errno)}
        let a = try read("sample.txt"), b = try read("linked.txt")
        guard a.key == original.key, a.confirmedLink(b), a.count == 2 else {
            throw Failure("已写入，但文件身份或链接数异常，请重新查询")
        }
    }
}

extension Fact {
    func confirmedLink(_ other: Fact) -> Bool {
        file && other.file && !cloud && !other.cloud && key.inode != 0 &&
        key == other.key && count > 1 && count == other.count
    }
}
