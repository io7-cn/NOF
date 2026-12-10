# NOF 开发说明

[English](../en/README.md) · [共享开发规范](../../.standards/docs/zh-CN/README.md)

NOF 由仓库维护者负责，当前维护者及验收责任人为 XmmShp。维护者在交付前指定
备份联系人和相关领域审查人。生效规范版本由 `.standards` Git 子模块记录的精确
提交确定，验证和发布期间不得跟随上游移动分支。

使用 `global.json` 固定的稳定版 .NET SDK 和工作负载集。运行时项目面向 .NET 11，
编译器生成器保留 `netstandard2.0`。格式、还原、构建和测试命令见
[框架开发规则](https://github.com/io7-cn/NOF/blob/main/.agents/rules/nof-dev.md)。克隆时使用 `--recurse-submodules`，
或运行 `git submodule update --init --recursive`；记录接入提交后运行
`python .standards/.ci/check-adoption.py`。

CI 和 CD 安装 `global.json` 固定的 SDK。运行依赖共享框架的应用时，请在部署
宿主安装 .NET Runtime 11.0.1 或更新的 11.0 补丁版本。Web 应用使用对应版本的
ASP.NET Core Runtime。独立部署的应用使用更新后的 SDK 重新发布，运行时容器
镜像使用已修补的基础镜像重新构建。

工作开始前创建关联工作项，使用 `feature/2-result-unions` 这样的全小写主题分支。
刷新 `main`，保留已有主题工作，通过拉取请求合入 `main`。
普通变更压缩为符合 Conventional Commits（约定式提交格式）的提交。破坏性更新
须在变更请求和最终提交正文说明兼容影响及迁移方法。

必过检查包含规范与贡献检查、Windows/Linux 构建及测试。Linux 另外执行格式检查
和 Native AOT（编译为原生可执行文件）验证。维护者结合验证结果和
[REV-02](https://github.com/io7-cn/standards/blob/f8e1e898c4667e3bb4a56d5c4e8ef7f12a5c38bb/docs/zh-CN/01-governance/review-standards.md)
建议的独立本地审查，授权精确候选版本。高风险变更应征求领域所有者的意见，
并深入审查失败与恢复路径。GitHub 对 `main` 的保护包括管理员，要求 Windows/Linux 检查、
`Standards and contribution policy`、解决评审讨论并保持分支最新。按照 REV-04，平台要求的
审批数量为 0。禁止强制推送和删除，合并角色限制为 XmmShp。

现有 `main` 交付工作流在验证后发布唯一版本的 nightly NuGet 包。稳定版由明确的
版本标签或已记录的手动工作流触发。既有已发布版本（包括 `v11.0.0`）不可变，
后续受保护发布标签必须具有可验证签名。主题分支验证不创建标签或稳定版。

另见[贡献说明](https://github.com/io7-cn/NOF/blob/main/CONTRIBUTING.md)、[架构](design/index.md)、
[安全报告](https://github.com/io7-cn/NOF/blob/main/SECURITY.md)和 [Apache 2.0 许可证](https://github.com/io7-cn/NOF/blob/main/LICENSE)。


## 指南

- [框架概览](overview.md)
- [贡献指南](contributing.md)
- [代码与文档组织](development/code-organization.md)
- [架构与迁移指南](design/index.md)
- [包使用指南](packages/index.md)
- [交互式 Sample](design/sample-workbench.md)
