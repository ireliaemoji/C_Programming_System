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

## 2026-12-07 账号删除与学校管理实施建议

用户于 2026-12-07 确认分步实施。迁移 016 实施密码恢复，017 实施班级移交。迁移 018 增加账号删除后台执行、异常重试和备份重放。学校另行保留数据的例外口径待试点确认。详见 [本机验证](../validation/2026-12-07-A-account-class-governance.md)。

```powershell
dotnet run --project server/CExam.Api -- operations-admin issue-password-recovery 12 student-account '校方核验通过'
dotnet run --project server/CExam.Api -- operations-admin transfer-class 12 101 successor '校方批准移交'
dotnet run --project server/CExam.Api -- operations-admin transfer-class 12 101 successor '校方批准移交' --apply
```

恢复凭证有效期 15 分钟，通过校方认可的渠道交给本人。学生在「找回密码」粘贴凭证并设置新密码，正式入口使用 HTTPS，本地邮件替身配置下可使用回环 HTTP。移交命令默认预览，结束后重跑加 `--apply`。对无法归入单班的已结束或作废考试，可用 `transfer-exam` 明确指定负责人。

### 管理员协助恢复密码

已验证邮箱可继续自助找回。学生无法使用原邮箱时，由授权操作员通过学校已有渠道核验身份，签发绑定目标账号、短时有效、一次性使用的恢复凭证，经校方认可的渠道交给本人。使用现有密码哈希逻辑，由本人设置新密码。同一事务消费凭证、更新密码并撤销所有会话。新凭证作废旧凭证，记录操作者、目标、事由和结果。学校协助范围限定在有权管理的账号，敏感角色走平台运维流程。验收覆盖过期、重复使用、跨校、并发消费和旧会话失效。

### 更换班级负责教师

接任者须为当前启用且已获同校授权的教师。命令先列出班级、原负责人、新负责人和涉及场次。执行时在事务中锁定并复核对象，更新班级负责人及可明确归属该班的考试管理权限，记录移交原因及前后负责人。保留题库归属、考试原作者、成员、分配、答卷和评分历史。建议用独立的当前考试负责人字段承接教师权限，覆盖答卷、报表、评分和事件查看，现有单场移交也应使用同一口径。

当前发布按班级展开学生名单，考试保存分配学生及创建人，没有持久化所选班级。新场次应保存发布对象。历史场次按确证关系或逐场确认处理，不从当前班级成员推断历史归属。多班和直接指定学生的场次单独确认负责人。首版常规移交安排在进行中考试结束之后，停用教师的紧急接管沿用已有单场操作口径。验收验证新旧教师的权限、跨校拒绝、多班历史场次以及学生记录和报表数字。

### 执行账号删除

沿用现有重新认证申请。申请时显示拟删除的数据、按已确认规则应保留的数据与期限。审批时生成可审查的处置清单，开始执行时停用账号、撤销会话和激活状态。使用有持久状态、可重试的后台任务，覆盖账号资料、练习、组织绑定、答卷、代码、成绩和评测残留。教师账号的班级与考试职责先交接。区分待审核、待执行、执行中、失败和完成，必要数据处理成功后才标记完成。保留最小操作审计，避免在日志保留原始个人内容。

后台采用原需求的默认口径，清除可识别的个人成绩、答卷、代码、练习、账号邮箱和凭证。学校预导入名册作为独立来源保留，解除账号绑定与激活。已发布参考率使用既有聚合快照，报表名单、CSV 和平均成绩按现存记录生成。保留随机化的停用账号占位用于历史外键，以及最小审批记录和备份重放凭据。教师应先移交班级及考试，课程题目停止发布，已发布试卷快照供历史考试使用。

```powershell
dotnet run --project server/CExam.Api -- operations-admin deletion-approve 25
dotnet run --project server/CExam.Api -- operations-admin deletion-approve 25 --apply
dotnet run --project server/CExam.Api -- operations-admin list-deletion-requests
dotnet run --project server/CExam.Api -- operations-admin deletion-receipts
dotnet run --project server/CExam.Api -- operations-admin deletion-reapply <fingerprint>
```

预览核对申请后加 `--apply`，API 后台执行。Failed 可用同一审批命令重试。运维按备份周期将删除凭据保存在独立的受控位置。恢复数据库后，在允许业务访问前逐条重放，核对命令退出码。已分发的 CSV、客户端本地副本、第三方邮件和备份文件的处置由各自保管方执行。试点需要确认这些副本的实际保留期限，以及是否启用学校明确批准的个人成绩保留例外。见 [本机删除验证](../validation/2026-12-07-A-account-deletion.md)。
