# 下一轮开发 · 2026-12-19 LOCAL-05

唯一开发目录为 `D:/UnityProject/c_program_system`，分支 `codex/local-development`，起点 `6aa2a34`。 已 fetch 核对 origin/codex/combined-exam-acceptance 与 HEAD 相同，包含 origin/main 的 4d7c946。[复验结果](../validation/2026-12-19-local-6aa2a34.md)。

P0 环境已恢复。P1 接口补传和接管已通过，Unity 双进程队列与账号隔离断言通过，下一步实测完整登录流程和真机断网。P2 布局批检通过，待现场交互。P3 已完成合成库恢复和健康接口初测，仍需业务负载与定时运维验证。

## 断网重启后的练习补传

编辑器复跑见[本机记录](../validation/2026-12-19-local-6aa2a34.md)。保留以下现场验收标准。

1. 使用合成账号完成文本练习，在保存未确认时离线并重启客户端。恢复网络后连续重试两次，核对服务端历史仅增加一条、客户端待发送项清空，切换账号无串数据。

## 功能与证据

业务版已有账号与班级、题库组卷、混合考试、隔离评测、练习、成绩与重判。抽查 server/CExam.Api 下迁移 022–024、SchoolExamRetention.cs、GradeExportRegister.cs 及更正和删号通知调用，客户端安全区逻辑见 client/Assets/Scripts/Infrastructure/ExamClientDemo.cs。未发现收尾任务书中明确承诺但整项缺失的功能，未逐条审计实现。

`5aa0309` 到 `6aa2a34` 仅文档变化。历史记录 docs/validation/2026-12-08-A-5aa0309-package.md（业务工作树）报告空库、021 → 024 升级、业务脚本和双端构建通过。本机运行结果见页首。

## 待办与通过条件

1. 补验重判及导出通知。按[模板](../validation/template.md)记录版本、操作与证据。
2. Windows 拖动窗口后保持题号、草稿和交卷状态。Android 真机安装，检查触屏、键盘与安全区，断网重启后文本练习恢复联网只补传一次。复验班级题包续权和撤权、双设备接管后旧端不能继续写入。iOS 仅核对可行性。
3. 试点尚缺部署与演练证据。核实 HTTPS、正式邮件、定时备份及恢复、健康告警、压测和模拟考试。旧成绩起算日和历史 CSV 去向须由教务核实，按业务版 docs/tasks/pilot-csv-disposition.md 追踪。删号默认继续清理，有明确存档依据再处理例外。
4. 多选题、学校激活指定邮箱校验暂缓。其他页面动态布局按实际障碍评估。以上不作为当前缺陷。
