# Luma Vault 许可与第三方资源

Required Notice: Copyright 2026 MingoYung and Luma Vault contributors

Luma Vault 的原创代码按 [PolyForm Noncommercial License 1.0.0](LICENSE.md) 发布，仅许可非商业用途。分发时请保留许可和所需声明。下列第三方材料遵循各自的许可。

| 资源 | 来源与说明 |
| --- | --- |
| 多语言词向量和分词器 | 来自 [Sentence Transformers](https://huggingface.co/sentence-transformers/static-similarity-mrl-multilingual-v1)。向量截取为 96 维并按行量化，分词器保留原文件。见 [Apache-2.0](input/vector/LICENSE.txt) 与 [版本和改动记录](input/vector/NOTICE.txt)。 |
| 平台图标 | 部分 SVG 来自 [LobeHub](https://github.com/lobehub/lobe-icons)，对应文件和 MIT 许可见 [图标声明](static/art/ICONS-LICENSE.txt)。服务名称和品牌标识用于区分对应服务，各商标权益归原权利人。 |
| WebView2 SDK | 构建脚本单独获取 Microsoft WebView2 SDK，并复制其 LICENSE 和 NOTICE 到桌面组件目录。 |
| 输入法 | 仓库提供 Luma 的 Lua 脚本、方案配置和图标。小狼毫和万象拼音的安装包及词库由使用者另行获取。 |

Python 依赖版本见 [requirements.txt](requirements.txt)。分发打包产物时请同时核对所含依赖的许可和声明。
