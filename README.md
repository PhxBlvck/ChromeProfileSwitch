# Chrome Profile Switch

按 **Ctrl + Shift + X**，在另一份 Chrome 个人资料中打开当前网页。

## 安装

适用于 Windows 10 / 11、Google Chrome 116 及以上版本，以及两份使用默认用户数据目录的普通 Chrome 个人资料。

1. 从 [最新 Release](https://github.com/PhxBlvck/ChromeProfileSwitch/releases/latest) 下载附件 **ChromeProfileSwitch.zip**。
2. 解压到准备长期存放的位置。打开解压后的 **ChromeProfileSwitch** 文件夹，双击 **install.cmd**，为当前 Windows 用户注册本机组件。安装不需要管理员权限。
3. 在第一份 Chrome 资料中打开 `chrome://extensions`，启用「开发者模式」，点击「加载已解压的扩展程序」，选择刚才目录中的 **extension** 文件夹。
4. 在第二份资料中重复上一步，选择**同一个 extension 文件夹**。可以保留其他 Chrome 资料，只在需要互切的两份中启用此扩展。

## 使用

点击工具栏上的扩展图标，或在 Chrome 中按 **Ctrl + Shift + X**。如需更改快捷键，打开 `chrome://extensions/shortcuts`。两份资料可以分别设置。

| 当前页面 | 切换行为 |
| --- | --- |
| 普通网页 | 向目标 Chrome 资料发送当前网址。Chrome 处理打开请求后关闭原标签页。 |
| 新标签页、Chrome 设置页、网页源代码等 | 由目标资料中的扩展接收地址并打开。 |
| 本地文件 | 在扩展详情中启用「允许访问文件网址」后可切换。 |
| 临时地址（如 `blob:`）、未获访问权限的本地文件 | 保留原页，在目标资料中打开新标签页。 |

切换会重新打开网址。浏览历史、滚动位置和未提交的表单内容不会随标签页转移。目标网站的加载或登录可能在原页关闭后才完成。

## 本机组件与隐私

扩展和本机组件都在本地运行，切换个人资料无需联网。扩展不读取 Cookie 或密码。

## 更新与卸载

- **更新**：将新版本解压并覆盖原安装位置，运行 `install.cmd`，然后在两份资料的扩展管理页分别点击「重新加载」。如果移动了安装目录，请重新注册并在两边加载新位置的 `extension` 文件夹。
- **卸载**：在两份资料的扩展管理页移除扩展，在安装目录打开终端运行 `.\install.cmd /uninstall`，然后删除解压目录。

## 从源码构建

在 Windows PowerShell 或 PowerShell 中，从仓库根目录运行以下命令。打包脚本使用 Windows 自带的 .NET Framework C# 编译器，测试使用 Node.js 22 或以上版本。

```powershell
.\scripts\package.ps1
node --test tests/release.test.mjs
```

发布包位于 `dist/ChromeProfileSwitch.zip`。GitHub Actions 在推送到 `main` 后构建并测试，按扩展清单中的版本自动创建 Release。

## 参与贡献

欢迎通过 [Issue](https://github.com/PhxBlvck/ChromeProfileSwitch/issues) 反馈问题或提出建议，也欢迎提交 [Pull Request](https://github.com/PhxBlvck/ChromeProfileSwitch/pulls)。

## 许可证

[MIT](LICENSE)
