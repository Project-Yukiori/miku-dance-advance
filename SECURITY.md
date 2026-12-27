# 安全说明

## 报告疑似漏洞

**请勿在公开 Issue、拉取请求或讨论中发布漏洞细节。** 如果工程或插件可能绕过授权、访问意外位置或执行非预期代码，请停止在日常环境中打开它，保留原件并记录受影响的版本。

1. 在[官方仓库](https://github.com/luochenYukitsune/miku-dance-advance)查看 Security 页。如果页面提供 **Report a vulnerability**，确认是该仓库的私密报告表单后再提交。
2. 如果没有私密入口，也没有维护者公布的其他保密渠道，可以在 [Issues](https://github.com/luochenYukitsune/miku-dance-advance/issues) **仅询问如何私下联系维护者**。在渠道确认前请保留细节，不上传样本或日志。
3. 私下报告时请注明版本、影响、触发条件和最小复现步骤。仅提供排查所需的信息，移除令牌、个人路径及私有工程数据。不要发送未获授权的模型、动作或插件包。

普通使用问题和功能建议按[贡献指南](CONTRIBUTING.md)公开反馈。

## 确认受影响的版本

- 当前主线源码的编辑器为 `Mda.App.exe`，插件清单使用 API 3。请附提交号，涉及插件时注明插件版本、契约程序集版本和已授予的权限。
- [v0.7.1-dev 预发行版](https://github.com/luochenYukitsune/miku-dance-advance/releases/tag/v0.7.1-dev)的入口为 `Mmd.Modern.App.exe`，使用 API 2。请按实际安装版本报告，勿假定它具有下述主线保护。

## 主线编辑器如何运行插件

**插件没有安全沙箱。** 两种运行方式下，插件都可能使用当前用户的文件和网络权限。只启用来源可信、内容与依赖都经过核对的插件。

- 仅声明 `editor.commands` 的普通命令插件默认在独立工作进程中运行。进程分离用于隔离故障。工作进程启动失败时，编辑器不会自动改在进程内运行该插件。
- 需要工作区、存储、界面或渲染等其他能力的第三方插件在编辑器进程内运行，故障可能导致编辑器崩溃。选择“信任并启用”前请确认插件及依赖的来源。依赖插件须分别授权，包内容或位置变化后需重新确认。

停用插件不能撤销它已经做出的文件或网络操作。遇到异常请先停用相关插件，保留工程备份，再查阅[插件运行方式](docs/development/plugins.md)和[迁移与排错](docs/development/plugins/migration-and-troubleshooting.md)。
