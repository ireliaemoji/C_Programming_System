# 2026-12-01 A 机学校名单验收

A 机 Windows，基线 `86ca7a1f142a24b971e4d86e31ffdcb50c1844cb` 加本轮本地名单变更。使用 .NET SDK 10.0.402、MySQL 8.4.9、Unity 2022.3.62f3c1。API、MySQL 和 Unity 使用隔离环境和合成数据。

| 项目 | 结果 |
| --- | --- |
| 编译与数据库 | .NET 构建通过，零警告、零错误。空库初始化和独立合成旧库 008 升至 009 已验证。旧库学号前导零及原记录保留 |
| 学校和授权 | 独立开通学校成功，可重复执行。教师兑换邀请后需要名单权限。学生和未获名单授权教师被拒绝。跨校提交同一预览被拒绝，两校可用相同学号 |
| 名单预览与签发 | 覆盖 CSV 引号、前导零、格式错误、重复、冲突、提交时内容变更与重复提交。预览无激活码，提交只返回新签发的码 |
| 补发与核对 | 旧码失效，新码可绑定。未绑定姓名和行政班可纠正。绑定后教师纠错被拒绝，校方核对结果写入操作记录 |
| Unity PC | `SampleScene` PlayMode 连接真实测试 API，从班级页进入名单、读取本地 CSV 文件、核对预览、确认签发两人并返回工作台。日志 `ROSTER_PLAYMODE_PASS SampleScene` |
| Unity 手机布局 | `MobileScene` PlayMode 连接同一测试 API，粘贴 CSV 文本，核对预览、确认签发两人并返回工作台。日志 `ROSTER_PLAYMODE_PASS MobileScene` |
| B 机和真机 | 未执行 |

在隔离测试 API 启用本地测试注册后，将 `ConnectionStrings__Default` 指向同一测试库。运行 `pwsh -NoProfile -File tools/test-school-roster.ps1 -ApiDll <API DLL> -BaseUrl <测试 API URL>`。API 复验证据为 `School roster checks passed.`。
