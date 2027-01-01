import SwiftUI

struct LinkConflicts:View {
    @ObservedObject var m:Model
    let job:Job
    @Environment(\.dismiss) private var dismiss
    @State private var selected:Int?
    @State private var choices = [String:LinkComparison]()
    @State private var checked = [String:LinkComparison]()
    @State private var errors = [String:String]()
    @State private var indices = [Int]()
    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            Label("处理冲突",systemImage:"exclamationmark.triangle").font(.title2.bold())
            Text("默认跳过冲突。选择同名文件进行比对，确认处理后返回预览。").foregroundStyle(.secondary)
            HStack {
                Text("文件名称"); Spacer()
                Text("冲突类型").frame(width:125,alignment:.leading)
                Text("比对结果").frame(width:120,alignment:.leading)
                Text("处理方式").frame(width:105,alignment:.leading)
            }.font(.caption).foregroundStyle(.secondary).padding(.horizontal,13)
            List(indices,id:\.self,selection:$selected) { n in
                let e = job.entries[n]
                HStack {
                    Label(String(e.dst.path.dropFirst(job.dest.path.count+1)),systemImage:e.dir ? "folder":"doc")
                        .lineLimit(1).truncationMode(.middle).help(e.dst.path)
                    Spacer()
                    Text(m.ui(e.result)).frame(width:125,alignment:.leading)
                    Text(comparisonLabel(e,n)).frame(width:120,alignment:.leading)
                    Text(m.ui(choices[e.dst.path] == nil ? "跳过":"备份后转换")).frame(width:105,alignment:.leading)
                }.frame(height:31).tag(n)
            }.listStyle(.inset).clipShape(RoundedRectangle(cornerRadius:10))
            if let selected {
                let e = job.entries[selected]
                let result = checked[e.dst.path]
                HStack {
                    Text("文件对比").font(.headline)
                    Spacer()
                    if result?.equal == true {Label("SHA-256 一致，尚未关联",systemImage:"checkmark.circle").foregroundColor(.good)}
                    else if let error = errors[e.dst.path] {Text(error).lineLimit(1).help(error).foregroundColor(.attention)}
                }
                HStack {
                    detail("来源文件",e.src,result?.source)
                    Divider()
                    detail("目标已有文件",e.dst,result?.conflict.target)
                }.frame(height:105).card()
                HStack {
                    Text("当前项目")
                    Picker("处理方式",selection:Binding(get:{choices[e.dst.path] != nil},set:{on in
                        if on, let result, result.equal {choices[e.dst.path] = result}
                        else {choices[e.dst.path] = nil}
                    })) {
                        Text("跳过").tag(false)
                        Text("备份后转为硬链接").tag(true)
                    }.labelsHidden().pickerStyle(.segmented).frame(width:280).disabled(result?.equal != true)
                }
                Text("只比较文件数据。转换前会重新校验并备份目标，转换后共享来源的内容、权限与扩展属性。").font(.callout).foregroundStyle(.secondary)
            }
            Divider()
            HStack {
                Text(m.ui.format("跳过 %lld · 转换 %lld",indices.count-choices.count,choices.count))
                Spacer()
                Button("取消"){dismiss()}.keyboardShortcut(.cancelAction)
                Button("确认处理"){if m.plan?.id == job.id {m.conversions = choices}; dismiss()}.buttonStyle(.borderedProminent)
            }
        }.padding(22).frame(width:755,height:574)
        .onAppear {
            indices = job.entries.indices.filter{job.entries[$0].conflict}
            choices = m.conversions
            checked = choices
            selected = indices.first
        }
        .task(id:selected) {
            guard let selected else {return}
            let e = job.entries[selected], root = job.destKey
            guard e.result == "同名冲突", checked[e.dst.path] == nil else {return}
            let worker = Task.detached(priority:.userInitiated){try Engine().compareLink(e,root:root)}
            do {
                let value = try await withTaskCancellationHandler(operation:{try await worker.value},onCancel:{worker.cancel()})
                if !Task.isCancelled {checked[e.dst.path] = value}
            } catch {if !Task.isCancelled {errors[e.dst.path] = m.ui.message(error.localizedDescription)}}
        }
    }
    private func comparisonLabel(_ e:Entry,_ n:Int)->String {
        if let v = checked[e.dst.path] {return m.ui(v.equal ? "内容相同":"内容不同")}
        if errors[e.dst.path] != nil {return m.ui("无法访问")}
        if e.result != "同名冲突" {return m.ui("不可转换")}
        return m.ui(selected == n ? "正在比对…":"待比对")
    }
    private func detail(_ title:LocalizedStringKey,_ url:URL,_ stamp:CopyStamp?)->some View {
        VStack(alignment:.leading,spacing:6) {
            HStack {Text(title).foregroundStyle(.secondary); Spacer(); RevealLink(url:url)}
            Text(url.lastPathComponent).bold().lineLimit(1).truncationMode(.middle)
            Text(url.deletingLastPathComponent().path).font(.caption).lineLimit(1).truncationMode(.middle).help(url.path)
            if let stamp {
                Text(bytes(stamp.bytes)+" · "+Date(timeIntervalSince1970:Double(stamp.seconds)).formatted(date:.numeric,time:.shortened))
                    .foregroundStyle(.secondary).font(.caption)
            }
        }.padding(.horizontal,15).frame(maxWidth:.infinity,alignment:.leading)
    }
}

struct LinkMini:View {
    @ObservedObject var m:Model
    var body:some View {
        Button {m.page = 1; m.links.showing = true} label:{
            VStack(spacing:9) {
                HStack {Text(m.ui(m.links.paused ? "已暂停":"清单进度")); Spacer(); Text(m.links.fraction,format:.percent.precision(.fractionLength(0))).foregroundColor(.blue)}.bold()
                ProgressView(value:m.links.fraction).tint(.blue)
                if m.links.speed > 0 && !m.links.paused {
                    HStack {Text(m.ui.format("%lld 个/秒",m.links.speed)); Spacer(); Text(m.ui.format("剩余 %lld 秒",m.links.remaining))}.font(.caption)
                }
            }.padding(13).card()
        }.buttonStyle(.plain).padding(.bottom,9)
    }
}

struct LinkTransfers:View {
    @ObservedObject var m:Model
    private var state:LinkWorkspace {m.links}
    var body:some View {
        VStack(spacing:12) {
            if state.count == 0 && state.results.isEmpty {
                Spacer()
                Empty(symbol:"link",title:"暂无硬链接任务",caption:"创建任务后可在这里查看进度。")
                Spacer()
            } else {
                ScrollView {
                    LazyVStack(alignment:.leading,spacing:14) {
                        if let task = state.active {
                            Text(m.ui(state.cancelling ? "正在取消…":state.paused ? "已暂停":"正在创建")).font(.headline)
                            current(task)
                        }
                        if !state.queue.isEmpty {
                            Text(m.ui.format("等待中 · %lld",state.queue.count)).font(.headline)
                            ForEach(state.queue) { task in
                                HStack {
                                    Place(url:task.plan.dest,name:task.plan.name+" → "+task.plan.dest.lastPathComponent)
                                    Text(m.ui.format("%lld 个硬链接",task.total)).foregroundStyle(.secondary)
                                    Button("取消排队"){m.removeWaitingLink(task.id)}
                                }.padding(16).card()
                            }
                        }
                        if !state.results.isEmpty {Text("本次结果").font(.headline)}
                        ForEach(state.results) { result in
                            VStack(alignment:.leading,spacing:9) {
                                HStack {
                                    Text(result.title).bold().lineLimit(1)
                                    Spacer()
                                    Text(m.ui(result.status)).foregroundColor(result.status == "成功" ? .good:.attention)
                                    if m.jobs.contains(where:{$0.id == result.id}) {
                                        Button("查看详情"){m.openLinkHistory(result.id)}.buttonStyle(.link)
                                    }
                                }
                                Text(m.ui.format("创建 %@ · 目录 %@ · 跳过 %@ · 失败 %@",result.counts.made.formatted(),result.counts.directories.formatted(),result.counts.skipped.formatted(),result.counts.failed.formatted()))
                                if !result.message.isEmpty {Text(result.message).foregroundColor(.attention).textSelection(.enabled)}
                                if !result.backups.isEmpty {
                                    DisclosureGroup("原文件备份"){Text(result.backups.joined(separator:"\n")).textSelection(.enabled)}
                                }
                            }.padding(16).card()
                        }
                    }.padding(2)
                }
            }
            HStack {
                Button("查看硬链接历史"){m.openLinkHistory()}.buttonStyle(.link)
                Spacer()
                if state.count > 0 {
                    Button(m.ui(state.hold ? "全部继续":"全部暂停")){m.pauseLinks(!state.hold,all:true)}.disabled(state.cancelling)
                }
                Button("新建硬链接"){m.links.showing = false}.buttonStyle(.borderedProminent)
            }.padding(.bottom,16)
        }
    }
    private func current(_ task:LinkRequest)->some View {
        let sample = state.sample
        return VStack(alignment:.leading,spacing:15) {
            HStack {
                Place(url:task.plan.dest,name:task.plan.name+" → "+task.plan.dest.lastPathComponent)
                Button(m.ui(state.paused ? "继续":"暂停")){m.pauseLinks(!state.paused)}.disabled(state.cancelling)
                Button("取消"){m.cancelLinks()}.disabled(state.cancelling)
            }
            HStack {
                Label(sample.current,systemImage:"doc").lineLimit(1).truncationMode(.middle)
                Spacer()
                Text("清单进度").font(.callout).foregroundStyle(.secondary)
                Text(state.fraction,format:.percent.precision(.fractionLength(0))).font(.title.bold()).foregroundColor(.blue)
            }
            ProgressView(value:state.fraction).tint(.blue).accessibilityLabel("清单进度")
            HStack {
                Text(m.ui.format("已创建 %@ / %@ 个硬链接",sample.made.formatted(),task.total.formatted()))
                    .help("进度按全部清单项计算，包括目录和跳过项。")
                Spacer()
                if state.speed > 0 && !state.paused {Text(m.ui.format("剩余 %lld 秒",state.remaining))}
            }.foregroundStyle(.secondary)
            Divider()
            HStack(spacing:0) {
                LinkMetric("link",sample.made.formatted(),"已创建",.blue)
                Divider()
                LinkMetric("clock",max(0,task.total-sample.made-sample.failed).formatted(),"待创建",.purple)
                Divider()
                LinkMetric("checkmark.circle",sample.skipped.formatted(),"已跳过",.good)
                Divider()
                LinkMetric("exclamationmark.triangle",sample.failed.formatted(),"创建失败",.attention)
            }.frame(height:45)
            Divider()
            HStack {
                Text("创建速度").bold()
                Text(state.paused ? "—":m.ui.format("%lld 个/秒",state.speed)).foregroundColor(.blue)
                Spacer()
                Text("最近 60 秒").foregroundStyle(.secondary)
            }
            ZStack {
                RateGraph(samples:state.rates,filled:true).fill(Color.blue.opacity(0.13))
                RateGraph(samples:state.rates,filled:false).stroke(Color.blue,lineWidth:2)
            }.frame(height:90).background(Color.blue.opacity(0.04),in:RoundedRectangle(cornerRadius:9))
        }.padding(20).card()
    }
}
