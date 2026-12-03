# 考试治理与账号停用

2026-12-03，用户确认实施这六项规则。迁移 015 增加治理记录、参考率快照、公开说明及账号停用状态。

| 规则 | 操作和数据口径 |
| --- | --- |
| 日志保留 | 从考试结束起默认保存 90 天，服务端设置 `Exams__EventRetentionDays` 可调整。后台启动和每小时清理。原 24 小时补传窗口继续独立使用。「学生答卷 → 考场日志保留」可暂停或恢复清理。待批准的作废和更正也暂停清理。 |
| 整场作废 | 教师在答卷页填写学生可见的补考说明和内部原因。开放前立即生效，开放后经所属学校的另一名授权复核员批准。作废后停止作答、交卷和评测，保留答卷与分数，学生从考试列表看补考说明。补考通过新建考试处理。 |
| 已开放成绩更正 | 在「查看答卷」发起分数或有效状态更正。「已发布考试 → 查看复核申请」查看或处理申请。批准仅更新目标答卷的公布结果，保留原逐题记录及原值、新值、原因和复核人。学生看到更正时间，之后的 CSV 使用当前结果。个人场次没有所属学校时，发布后复核入口返回冲突。 |
| 无效说明 | 教师分别填写公开分类、公开说明和内部原因。学生在成绩开放后看到公开内容，通过课程教师或学校既有渠道复核。已有无效答卷可显示原状态。 |
| 参考率 | 已交卷除以应考，含自动交卷和无效答卷，撤销访问的分配在首次开放时剔除。第一次开放冻结应考和已交数量。此前已开放的场次按迁移时数据建立快照。后发现名单错误可由管理员重算并记录前后的数量。作废和零应考显示「—」。 |
| 账号停用和删除申请 | 停用即撤销会话，已保存答卷保留；恢复后重新登录。在设置中重新输入密码可以提交删除申请及查询进度。管理员通过本地命令停用、恢复、标记审核状态和移交停用教师的考试。学校试点仍需指定资料、练习、成绩及审计记录的保留范围和期限，再安排物理清理。 |

## 管理操作

沿用具有数据库访问权限的本地应用管理员。设置指向目标 API 数据库的连接串。下列编号和账号均为示例。复核员须是已兑换本校授权、由学校指定的启用教师账号。

```powershell
dotnet run --project server/CExam.Api -- operations-admin grant-reviewer 12 school-reviewer
dotnet run --project server/CExam.Api -- operations-admin revoke-reviewer 12 school-reviewer
dotnet run --project server/CExam.Api -- operations-admin disable account-name '停用原因'
dotnet run --project server/CExam.Api -- operations-admin restore account-name '恢复原因'
dotnet run --project server/CExam.Api -- operations-admin transfer-exam 101 successor '校方批准移交'
dotnet run --project server/CExam.Api -- operations-admin recount-attendance 101 '名单修正原因'
dotnet run --project server/CExam.Api -- operations-admin list-deletion-requests
dotnet run --project server/CExam.Api -- operations-admin deletion-status 25 Reviewing
dotnet run --project server/CExam.Api -- operations-admin deletion-status 25 Rejected
```

实际验证见 [A 机记录](../validation/2026-12-03-A-exam-governance.md)。

## B 机复验

从验收分支获取引入迁移 015 的提交，使用同一版本的 API 与 Unity。分别运行空库和含已开放成绩的隔离旧库。执行 A 机记录中的治理脚本，使用合成账号复验同校复核授权与撤销、作废与更正、公开说明、参考率冻结和删除申请。PC 与手机布局的完整操作按 [统一验收交接](2026-11-30-B-combined-exam-acceptance.md#2026-12-03-交接)记录。
