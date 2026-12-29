import SwiftUI

struct Creation:View {
    @ObservedObject var m:Model

    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            Text("来源   \(m.sources.count)").font(.headline)
            VStack(spacing:0) {
                if !m.sources.isEmpty {
                    ScrollView {
                        LazyVStack {
                            ForEach(m.sources,id:\.self){ s in
                                HStack {
                                    Place(url:s.url)
                                    Button {m.sources.removeAll{$0==s};m.preview()} label:{ Image(systemName:"xmark") }.buttonStyle(.plain).help("移除来源").accessibilityLabel("移除来源").accessibilityValue(s.url.lastPathComponent)
                                }.padding(.horizontal,16)
                            }
                        }.padding(.vertical,10)
                    }.frame(height:min(150,CGFloat(m.sources.count*54+12)))
                }
                Button {pick {m.add($0)}} label:{
                    Label("拖入文件或文件夹，或点击添加",systemImage:"plus").foregroundColor(.blue).frame(maxWidth:.infinity).padding(.vertical,16).background(Color.blue.opacity(0.06))
                }.buttonStyle(.plain)
            }.clipShape(RoundedRectangle(cornerRadius:12)).card().filesDrop{m.add($0)}
            Text("目标目录").font(.headline)
            HStack {
                if let d = m.dest { Place(url:d) }
                else { Label("拖入目标父目录",systemImage:"folder").foregroundStyle(.secondary); Spacer() }
                Button("选择目录…"){ pick(false,many:false){m.dest = $0.first; m.preview()} }
            }.padding(15).card().filesDrop{m.dest = $0.first;m.preview()}
            HStack { Text("创建预览").font(.headline); Spacer(); Text("保留目录结构与空目录").foregroundStyle(.secondary) }
            if let j = m.plan {
                preview(j)
            } else {
                Spacer()
                HStack {
                    Text("选择来源和目标后自动预检").foregroundStyle(.secondary)
                    Spacer()
                    Button("重新预检"){m.preview()}.disabled(m.dest == nil || m.sources.isEmpty)
                }.padding(.bottom,20)
            }
        }
    }
    func preview(_ j:Job) -> some View {
        let files = j.files
        let count = files.filter{$0.result=="待创建"}.count
        let skip = files.filter{$0.result=="已关联"}.count
        let warnings = j.entries.filter{!["待创建","已关联","目录","合并"].contains($0.result)}.count
        return VStack(spacing:0) {
            ScrollView {
                LazyVStack(alignment:.leading,spacing:9) {
                    Label(j.dest.path,systemImage:"folder.fill").bold().lineLimit(1)
                    ForEach(j.entries.indices,id:\.self){ i in
                        let e = j.entries[i]
                        HStack {
                            Image(systemName:e.dir ? "folder.fill":"doc").foregroundColor(.blue)
                            Text(String(e.dst.path.dropFirst(j.dest.path.count))).lineLimit(1).truncationMode(.middle).help(e.dst.path)
                            Spacer()
                            Text(m.ui.message(e.result)).foregroundColor(["待创建","目录","合并","已关联"].contains(e.result) ? .secondary:.attention)
                        }.padding(.leading,20)
                    }
                }.padding(14)
            }.card().frame(minHeight:75)
            Stats(values:[files.count,count,skip,warnings],names:["文件总数","待创建","已关联，将跳过","冲突或跳过"],icons:["doc","plus","link","exclamationmark.triangle"])
            Divider()
            HStack {
                Text("不覆盖已有文件。原地修改内容会影响所有关联路径。").foregroundStyle(.secondary)
                Spacer()
                Button("创建 \(count) 个硬链接"){m.create()}.buttonStyle(.borderedProminent).disabled(count==0 && !j.entries.contains{$0.result=="目录"})
            }.padding(.vertical,12)
        }
    }
}
