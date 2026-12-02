# A 机试卷模板与考前说明验证

2026-12-02，基线 `fd4c6d5` 加本地改动。使用隔离 API、MySQL 8.4.9 与 Unity 2022.3.62f3c1 工程。

| 检查 | 结果 |
| --- | --- |
| API 构建和迁移 | .NET 构建零警告、零错误。空库运行成功，010 旧库升级至 011 后保留合成学校记录。 |
| 模板与考前说明 | `tools/test-exam-templates.ps1` 通过。同一模板发至两个班，保存模板版本和定制分值，旧预览拒绝发布，题库编辑后须重新预览，旧试卷题干、分值和说明保留。未分配学生无法读取说明，读取说明不创建答卷。直接发卷和未开考的限制均通过。 |
| 考试闭环回归 | `tools/test-business-boundaries.ps1` 通过接管、答案版本、重复交卷、快照、批改与历史成绩、提前与超时限制及跨班校验。第二教师专用子项未执行。 |
| Unity PC 与手机布局 | `SampleScene` 和 `MobileScene` 在 PlayMode 连接隔离 API，均走通新建模板、保存、发布预览、发布、学生读取说明和确认开考。日志为 `TEMPLATE_SMOKE_PASS SampleScene` 与 `TEMPLATE_SMOKE_PASS MobileScene`。 |
| 待复验 | B 机、Android 真机。 |

复验时在一次性数据库启动含迁移 011 的 API，启用合成账号，执行 `tools/test-exam-templates.ps1 -BaseUrl <隔离 API URL>`。
