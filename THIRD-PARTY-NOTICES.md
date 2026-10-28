# 第三方程式声明 / Third-Party Notices

本仓库包含的第三方程式列表。这些内容**不受**本仓库根目录 LICENSE 约束，
而是遵循其各自的许可条款。

---

## 1. Microsoft SysVAD Virtual Audio Device Driver Sample

| 项目 | 内容 |
| --- | --- |
| 位置 | `src/archive/Driver/` |
| 文件数 | 203 |
| 来源 | Microsoft Windows Driver Samples（`Windows-driver-samples`，`audio/sysvad`） |
| 版权 | Copyright (c) Microsoft Corporation. All rights reserved. |
| 许可证 | **Microsoft Public License (MS-PL)** |
| 用途 | 参考实现存档，不参与本项目构建，不随安装包分发 |

### 说明

`src/archive/Driver/` 为微软官方 SysVAD 虚拟音频设备驱动示例的冻结副本，用于
理解 Windows 音频驱动模型与虚拟设备接入方式。本项目**未修改**该目录内容，
也未将其编译产物随安装包分发。

该目录下的 `x64/Debug/*.cer`、`*.cat` 为 WDK 测试构建过程中生成的
**测试签名证书与目录文件**，仅包含公钥信息，**不包含任何私钥**，不可用于
生产签名。

### MS-PL 许可全文

```
The Microsoft Public License (MS-PL)
Copyright (c) 2015 Microsoft

This license governs use of the accompanying software. If you use the software, you
 accept this license. If you do not accept the license, do not use the software.

1. Definitions
 The terms "reproduce," "reproduction," "derivative works," and "distribution" have the
 same meaning here as under U.S. copyright law.
 A "contribution" is the original software, or any additions or changes to the software.
 A "contributor" is any person that distributes its contribution under this license.
 "Licensed patents" are a contributor's patent claims that read directly on its contribution.

2. Grant of Rights
 (A) Copyright Grant- Subject to the terms of this license, including the license conditions and limitations in section 3, each contributor grants you a non-exclusive, worldwide, royalty-free copyright license to reproduce its contribution, prepare derivative works of its contribution, and distribute its contribution or any derivative works that you create.
 (B) Patent Grant- Subject to the terms of this license, including the license conditions and limitations in section 3, each contributor grants you a non-exclusive, worldwide, royalty-free license under its licensed patents to make, have made, use, sell, offer for sale, import, and/or otherwise dispose of its contribution in the software or derivative works of the contribution in the software.

3. Conditions and Limitations
 (A) No Trademark License- This license does not grant you rights to use any contributors' name, logo, or trademarks.
 (B) If you bring a patent claim against any contributor over patents that you claim are infringed by the software, your patent license from such contributor to the software ends automatically.
 (C) If you distribute any portion of the software, you must retain all copyright, patent, trademark, and attribution notices that are present in the software.
 (D) If you distribute any portion of the software in source code form, you may do so only under this license by including a complete copy of this license with your distribution. If you distribute any portion of the software in compiled or object code form, you may only do so under a license that complies with this license.
 (E) The software is licensed "as-is." You bear the risk of using it. The contributors give no express warranties, guarantees or conditions. You may have additional consumer rights under your local laws which this license cannot change. To the extent permitted under your local laws, the contributors exclude the implied warranties of merchantability, fitness for a particular purpose and non-infringement.
```

### 再分发条件小结

- 允许再分发源码与二进制，允许修改，允许商业使用。
- **必须保留**软件中现有的版权、专利、商标与归属声明（第 3.C 条）。
- 以源码形式分发时，**必须附带本许可全文**（第 3.D 条）。
- 不授予商标使用权（第 3.A 条）。

---

## 2. 未包含的第三方组件

- 本仓库**不含**任何 Steinberg VST3 SDK 源码；VST3 接口为按公开规范自行实现。
- 本仓库**不含**任何商业 VST3 插件二进制。文档中提及的插件均为用户自行安装的
  第三方产品，其许可由各自厂商提供。
- 本项目未引用任何 NuGet 第三方包，`Directory.Build.props` 与各 `.csproj`
  仅声明 `net10.0-windows` 目标框架。

---

如对上述归属或条款有疑问，请联系仓库所有者。
