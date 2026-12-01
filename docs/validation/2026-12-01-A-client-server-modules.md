# A 机客户端与服务端模块化验证

2026-12-01。基线为 `86ca7a1` 加本地报表和客户端改动。Windows、Unity 2022.3.62f3c1、.NET SDK 10.0.402、MySQL 8.4.9。使用隔离 API、Unity 项目及合成库。

| 验证 | 结果 |
| --- | --- |
| .NET 编译 | 零警告、零错误 |
| `test-phase-closeout.ps1` | 练习与错题、成绩报表、缺考和 CSV 通过 |
| `test-business-boundaries.ps1` | 答卷接管、revision、重复交卷、试卷快照、评分回看、过期、未开始及跨班级通过。脚本的第二教师参数本轮未传入 |
| 账户与学校 | `test-accounts.ps1`、`test-school-roster.ps1`、`test-school-identity.ps1`、`test-teacher-school.ps1` 和 `test-class-administration.ps1` 通过。连续运行时发生过共享回环 IP 的 429，分开重跑通过 |
| Unity PC 与手机布局 | 两套场景编译并连接真实 API。进入找回密码表单，教师登录与切页，选班带入组卷，手工班级输入保留，进入独立名单页，退出时清空组卷字段，随后学生重新登录，学校身份和邀请码入口通过。日志为 `MODULAR_SMOKE_PASS SampleScene` 和 `MODULAR_SMOKE_PASS MobileScene` |
| 其余 | 本轮未执行启用 Docker 的程序评测回归、Unity 真断网恢复、Android 真机及 B 机复验 |

两套 UI 已验证符合本轮覆盖的交互。正式作答接管、结算和重复交卷已通过服务端回归，真实移动设备及跨机器验收分别按项目部署记录安排。
