# 配置参考

BoxForge 使用 profile 描述功能、DNS、路由和连接调优。
CLI 使用以下配置规则；未提供覆盖时保留内置生成策略。
旧环境开关不再兼容；不会静默忽略旧键。

Core 的 profile 错误使用 `ProfileValidationException`（直接继承 `Exception`，应按具体类型捕获），
其 `Diagnostics` 提供不含输入值的错误码和配置位置，详见[诊断与校验归属](architecture.md#诊断与校验归属)。

## 配置表

<!-- BEGIN GENERATED:profile-defaults -->
由[内置 profile 源码](https://github.com/eurekaevan/BoxForge/blob/main/src/BoxForge.Core/Configuration/default-profile.json)生成；平台列仅列出内置覆盖，未列出的值继承根默认值。
对象数组的完整内容见内置 profile；下表的数组是默认数据，覆盖操作见后文。

更新事实来源后运行 `python3 scripts/generate-contract-docs.py`；CI 使用 `--check` 拒绝过期片段。

| 配置路径 | 根默认值 | 平台覆盖 |
| --- | --- | --- |
| `log.level` | `"Warn"` | — |
| `features.tailscale.enabled` | `true` | — |
| `features.tailscale.taildrop_directory` | `"$HOME/Downloads/Taildrop"` | Android: `"Taildrop"`；Windows: `"$USERPROFILE\\Downloads\\Taildrop"` |
| `features.tailscale.accept_routes` | `true` | — |
| `features.tailscale.on_demand` | `true` | — |
| `features.api.enabled` | `false` | — |
| `features.api.listen_port` | `9090` | — |
| `dns.address_family` | `"Ipv4Only"` | — |
| `dns.address_mode` | `"RealIp"` | — |
| `dns.local_domain_suffixes` | `["home.arpa","internal","lan","local","localdomain","localhost"]` | — |
| `dns.fakeip.inet4_range` | `"198.18.0.0/15"` | — |
| `dns.fakeip.inet6_range` | `"2001:2::/48"` | — |
| `dns.fakeip.realip_domains` | `[]` | — |
| `dns.fakeip.realip_domain_suffixes` | `[]` | — |
| `dns.selection_mode` | `"ParallelFastest"` | Android: `"SequentialFallback"` |
| `dns.timeout` | `"3s"` | — |
| `dns.cache_capacity` | `4096` | — |
| `dns.control_resolver` | `"DomesticPrimary"` | — |
| `dns.resolvers.domestic_primary.server` | `"223.5.5.5"` | — |
| `dns.resolvers.domestic_primary.server_name` | `"dns.alidns.com"` | — |
| `dns.resolvers.domestic_secondary.server` | `"223.6.6.6"` | — |
| `dns.resolvers.domestic_secondary.server_name` | `"dns.alidns.com"` | — |
| `dns.resolvers.proxy_primary.server` | `"1.1.1.1"` | — |
| `dns.resolvers.proxy_primary.server_name` | `"cloudflare-dns.com"` | — |
| `dns.resolvers.proxy_secondary.server` | `"8.8.8.8"` | — |
| `dns.resolvers.proxy_secondary.server_name` | `"dns.google"` | — |
| `route.block.domain` | `[]` | — |
| `route.block.domain_suffix` | `["mcdn.bilivideo.cn","mcdn.bilivideo.com","szbdyd.com","mountaintoys.cn"]` | — |
| `route.block.domain_wildcard` | `["*pcdn*.biliapi.net"]` | — |
| `route.regions` | 4 项（见内置 profile） | — |
| `route.services` | 6 项（见内置 profile） | Windows: `{"patch":[{"id":"games","process_name":{"append":["Warframe.x64.exe"]}}]}` |
| `route.rule_sets` | 9 项（见内置 profile） | — |
| `route.main_default_region` | `"us"` | — |
| `route.sniff.timeout` | `"300ms"` | — |
| `route.sniff.excluded_ports` | `[21,22,2525,3306,5900]` | — |
| `route.tun.addresses` | `["172.19.0.1/30","fd32:f937:4cd0:1::1/126"]` | — |
| `route.tun.strict_route` | `true` | Android: `null` |
| `route.tun.auto_redirect` | `null` | Linux: `true` |
| `route.tun.multi_queue` | `null` | Linux: `true` |
| `tuning.connect_timeout` | `"5s"` | — |
| `tuning.tcp_keep_alive` | `"1m"` | Android: `null` |
| `tuning.tcp_keep_alive_interval` | `"30s"` | Android: `null` |
| `tuning.url_test_interval` | `"1m"` | Android: `"3m"` |
| `tuning.url_test_url` | `"https://www.gstatic.com/generate_204"` | — |
| `tuning.url_test_tolerance` | `50` | — |
| `tuning.url_test_idle_timeout` | `"30m"` | — |
| `privacy.block_stun` | `true` | — |
| `privacy.stun_allow.outbound` | `"Proxy"` | Windows: `"Route"` |
| `privacy.stun_allow.domain` | `[]` | — |
| `privacy.stun_allow.domain_suffix` | `[]` | — |
| `privacy.stun_allow.ip_cidr` | `[]` | — |
| `privacy.stun_allow.process_name` | `[]` | Windows: `{"append":["Warframe.x64.exe"]}` |
<!-- END GENERATED:profile-defaults -->

sing-box API 启用后生成仅监听 `127.0.0.1` 的 service（默认端口 `9090`，可通过 `features.api.listen_port` 调整）和 Dashboard。
Dashboard 使用独立直连 HTTP client；
远程规则集复用主组按 `route.main_default_region`（默认 `us`）规划的初始目标，
绑定对应地区的默认 AUTO 或单个节点；无该地区节点时复用主组回退顺序。
主组运行时切换不改变下载出口。控制面不开放远程监听或共享 secret。

## 统一 profile

CLI 使用 `generate --profile profile.json`；也可通过 `BOXFORGE_Profile` 指定启动文件。
显式参数优先，相对路径以进程工作目录为基准。CLI 在单次进程内使用不可变宿主快照；
修改文件或环境变量需要重新运行。

Core 注册只读取传入的 `IConfiguration`，不会自行读取进程环境变量。
CLI 在宿主边界加载并校验独立的 `BOXFORGE_` 环境配置快照，直接传入 Core；
无前缀环境变量和 `appsettings*.json` 不会参与 profile 解析。
显式 `--profile` 路径仍优先于环境路径。嵌入其他宿主时，普通 `runtime`、`policies`、
`regions`、`services`、`rule_sets`、`resolvers` 节不属于 BoxForge 配置，也不会作为遗留键拒绝；
专用旧开关 `Tailscale`、`TailscaleEnabled`、`TailscaleAndroidEnabled`、`SingboxApi` 仍拒绝。
这不放宽 profile 文件或请求的严格结构校验；`BOXFORGE_regions` 等未知环境路径仍拒绝。

文件与请求均使用 JSON 对象。根对象接受 `log`、`features`、`dns`、
`route`、`tuning`、`privacy`、`platforms`。前六个分区保存跨平台值；
`platforms.Android`、`platforms.Linux`、`platforms.Windows` 是同结构的稀疏覆盖层，
可包含六个分区，但不得嵌套 `platforms`。根与平台层均无 `version` 字段；
提供该字段会按普通未知键拒绝。

合并采用按来源分层（Source-major）：依次应用
内置（根 → 平台）→ 用户文件（根 → 平台）→ 统一环境（根 → 平台）→ 请求（根 → 平台）。
后面的来源总覆盖前面的来源；同一来源内，平台层覆盖根值。请求仅影响当前转换，不改变宿主或并发请求。
省略字段继承前值。未知键、重复 JSON 键、无效类型或悬空引用均拒绝。
只有既有可空字段接受 `null`：`route.tun.strict_route`、`route.tun.auto_redirect`、
`route.tun.multi_queue`、`tuning.tcp_keep_alive`、`tuning.tcp_keep_alive_interval`、
服务的 `default_region`。

```json
{
  "log": { "level": "Info" },
  "features": { "tailscale": { "enabled": false } },
  "route": { "sniff": { "timeout": "500ms", "excluded_ports": { "replace": [22, 3306] } } },
  "platforms": {
    "Android": { "features": { "tailscale": { "enabled": true } } },
    "Linux": { "route": { "tun": { "addresses": { "replace": ["172.20.0.1/30", "fd01::1/126"] } } } }
  }
}
```

地址族接受 `Ipv4Only` 或 `DualStack`，默认使用 `Ipv4Only`（全局 IPv4，直连与代理流量都拒绝 IPv6）。
`Ipv4Only` 使用 `dns.strategy = ipv4_only`，让全部客户端 AAAA 查询在规则链首部返回空 `NOERROR`，
并在 DNS 劫持之后以单道 `ip_version: 6` 拒绝所有 IPv6。
`DualStack` 保留客户端 DNS、路由与代理控制面的完整双栈，不按出口地址判断，也不探测公网可达性。
`Ipv4Only` 的节点域名与规则集 HTTP client 均使用 `ipv4_only` 控制面解析，并拒绝 IPv6 字面量代理节点；
`DualStack` 不强制控制面解析地址族，仅来源显式 `ip-version: ipv4` 的节点绑定 `ipv4_only` resolver。
DIRECT 在 `Ipv4Only` 下使用 `ipv4_only`，在 `DualStack` 下使用 `prefer_ipv4`。
详细边界见[DNS 与路由策略](routing-and-dns.md#dns-分类与控制面解析)。
`dns.address_mode` 接受 `RealIp`（默认）或 `FakeIp`。`RealIp` 不生成 FakeIP server、
FakeIP DNS 规则或 `store_fakeip`；`FakeIp` 仅让非国内解析池的 A/AAAA 查询返回合成地址，
国内 `cn` 域名始终进入真实解析池。非地址查询、广告与自定义阻断、Tailscale DNS、
主备回退和并行竞速语义保持不变。
`dns.fakeip.inet4_range`（默认 `198.18.0.0/15`）必须为规范 IPv4 CIDR，且位于保留用途的
`198.18.0.0/15` 内；`inet6_range`（默认 `2001:2::/48`）必须位于 `2001:2::/48` 内，
仅在 `DualStack` 输出，`Ipv4Only` 仍保留最前面的 AAAA 空 `NOERROR`。
锁定内核的 FakeIP store 在首次分配时会跳过 1024 个地址，并跳过网络、首个可用和广播地址；
为保证跳过之后仍有足够的分配空间，每个范围至少需要 1024 个可用地址：IPv4 前缀不得大于
`/21`，IPv6 不得大于 `/117`。过小的池会快速回绕并覆盖仍在使用的映射，`/31`、`/32`
还会分配出范围外的地址。
两组范围在 `FakeIp` 模式下不得与 TUN 捕获地址或 resolver 地址重叠。
IPv6 不使用普通私网 ULA `fc00::/7`，合成地址限定在上述基准测试保留范围。
FakeIP 规则只匹配 A/AAAA；HTTPS/SVCB（Type 65）等非地址查询继续进入真实 DoH，
以保留 ALPN、ECH 等记录。若客户端优先使用 HTTPS 记录中的 `ipv4hint`，可能直接使用真实 IP 连接。
`log.level` 接受 `Trace`、`Debug`、`Info`、`Warn`（默认）、`Error`、`Fatal`、`Panic`（反序列化不区分大小写，输出为 sing-box 小写日志级别）。
`features.api.listen_port` 默认 `9090`（范围 `1–65535`），监听地址固定为 `127.0.0.1`，允许的浏览器 origin 自动派生为同端口的 `127.0.0.1` 与 `localhost`。
`features.tailscale.accept_routes` 和 `features.tailscale.on_demand` 均默认 `true`。

`dns.local_domain_suffixes` 默认为 `home.arpa`、`internal`、`lan`、`local`、`localdomain`、`localhost`。
命中的后缀在 `RealIp` 和 `FakeIp` 下均优先交给 `dns-local` 系统本地 DNS，不进入公网 DoH 或 FakeIP；
可通过常规数组操作增减或清空（清空时省略 `dns-local` server 及规则）。能否解析局域网名称取决于系统及其上游，`type: local` 不等于提供 mDNS 服务。
`dns.fakeip.realip_domains`、`dns.fakeip.realip_domain_suffixes` 默认均为空，是禁止生成 FakeIP 的例外域名（按小写下发），
只排除对应解析池的 FakeIP 规则，仍使用该池原有的真实 DNS 主备解析，不会强制切换到直连解析器。
DNS 模式接受 `SequentialFallback` 或 `ParallelFastest`。超时和间隔必须是正 Go duration；DNS 缓存容量为正，URL test
容差为 1–65535ms，默认 50ms；不接受 `0`，因为锁定核心会将它解释为默认 50ms，无法实现零容差。
探测 URL 只接受不带用户信息和片段的 HTTP(S) URL。
平台生效的 `tuning.url_test_interval` 必须小于或等于 `tuning.url_test_idle_timeout`，并在 profile 校验阶段直接检查。
例如 Android 默认周期为 3 分钟，空闲超时不能仅设为 2 分钟。
顺序 DNS 首选预算取 `dns.timeout` 和 `2s` 中较短者，备用仍使用 `dns.timeout`。
TUN 地址（`route.tun.addresses`）须包含规范格式的 IPv4 和 IPv6 CIDR，前缀长度不得包含前导零（如 `/030`）；`route.tun.multi_queue: true` 仅支持 Linux。
`route.tun.auto_redirect: true` 仅控制 TUN 的内核重定向实现，支持 Linux 和 root Android，Windows 在 profile 校验时拒绝。
Android 需要 root 服务或 root shell，普通 VPN 客户端不支持该模式。
Windows、Android 的默认 `auto_redirect` 为 `null`。
`route.sniff.excluded_ports` 仅排除 TCP 目标端口，不影响 UDP 的 QUIC/STUN 嗅探；
端口为不重复的 1～65535 整数。`route.sniff.timeout` 是嗅探超时设置，不代表每条连接固定增加该时长。
`privacy.block_stun` 默认为 `true`。视频会议或游戏需要 STUN 时，可设为 `false`，
移除 STUN 嗅探和专用拒绝规则，保留 QUIC 嗅探及普通 UDP 分流。允许 STUN 可能使应用获知出口地址。
国内公网 IP（`cnip`）也在嗅探、STUN/广告拒绝和相应服务优先级之后匹配直连。

### STUN 白名单

保留 `privacy.block_stun: true` 时，可用 `privacy.stun_allow` 为识别出的 UDP STUN 设置例外。
Windows 默认允许星际战甲的 [Warframe.x64.exe](https://support.warframe.com/hc/en-us/articles/201541334-Basic-Network-Troubleshooting-Guide)
的 STUN 继续常规分流（`Route`），公网流量按进程匹配 `🎮 GAMES`，私网流量直连。Linux 和 Android 默认白名单为空。关闭阻断时白名单不参与路由。

如需移除星际战甲例外，可在 `platforms.Windows.privacy.stun_allow` 中设置
`"process_name": { "remove": ["Warframe.x64.exe"] }`。

以下条件**任意一项**命中即放行，所有条目共用同一种处理模式。数组按下文的覆盖操作填写。

- `process_name` 按本机进程文件名匹配，适用于 Windows 和 Linux。无法识别进程时该条件不命中。
  同名进程也会命中。普通游戏流量由下文的服务进程规则控制，两处配置相互独立。
- `domain` 和 `domain_suffix` 匹配目标域名和域名后缀，依赖路由时已有的域名信息。
- `ip_cidr` 匹配目标 IPv4/IPv6 网络地址，单个 IP 使用 /32 或 /128。

| `outbound` | 通过广告和自定义域名阻断后的行为 |
| --- | --- |
| `Proxy`（全局默认） | 使用规则集下载的初始 AUTO 或节点，不跟随策略组手动切换。无代理节点时拒绝。节点需支持 UDP |
| `Direct` | 走 DIRECT，可能暴露真实公网出口地址 |
| `Route`（Windows 默认） | 继续私网、服务和国内等常规分流。无代理节点或策略组选中 DIRECT 时可能直连 |

旧配置须删除 `privacy.stun_allow.proxy_group`，包括显式的 `null`，否则会因未知字段被拒绝。
需要跟随策略组切换时，使用 `"outbound": "Route"`，在 `route.services` 中匹配对应进程或域名。
仅在白名单中填写进程名不会创建服务路由。需要无节点时拒绝 STUN 的用户可显式指定 `Proxy`。

调优只补齐来源节点缺失的值；
例如 `tcp_keep_alive: null` 取消平台默认值，不会清除节点显式设置。

### 数组操作

覆盖已有数组路径时不能直接写数组，必须使用显式操作对象。
整体操作 `replace`、`append`、`remove` 均接受数组，固定依次执行替换、追加、删除，
与 JSON 键的书写顺序无关。`replace: []` 清空，`append: []` 和 `remove: []` 不改变值。
空操作对象、未知操作、错误类型或找不到的删除项会拒绝整个覆盖。

```json
{
  "route": {
    "sniff": {
      "excluded_ports": { "append": [8080], "remove": [21] }
    }
  }
}
```

`remove` 按元素完整 JSON 值深比较，不按 `id` 或 `tag` 匹配；对象属性顺序不影响匹配，
数组顺序属于值的一部分。完整对象中省略的可选字段按声明的默认值比较。例如，追加纯进程组后，
下一层可用同一份对象将它删除；若该组已增加域名，原对象就不再匹配。只按 ID 删除可用 `remove_by_key`。
叠加及 `remove` 使用原始配置值：例如规则源的
`update_interval: "1d"` 与 `"24h"` 不作为相同元素匹配，单 tag 的 URL 模板也不会提前展开。
整体操作不按 ID 隐式合并，也不拆分批量来源。

操作 payload 中的新实体是完整数据对象，其内部数组是普通数据数组，
例如追加服务的 `rule_sets: ["games"]`，或追加来源的 `tags: ["netflix"]`。
这与对已有数组路径进行覆盖所需的操作包装不同。新增实体必须包含所有必填字段。

对象数组另支持以下显式按键操作。地区与服务使用 `id`；规则集来源使用
`tag` 选择其 `tags` 中包含该标签的整个来源对象，修改会影响该组全部标签，不自动拆组。

| 操作 | 内容 | 位置语义 |
| --- | --- | --- |
| `patch` | 含选择键的部分对象，其余字段递归覆盖 | 保留原位置和未提供的字段 |
| `set` | 含选择键的完整对象 | 在原位置替换；缺少必填字段拒绝 |
| `remove_by_key` | 仅含选择键的对象 | 删除匹配项 |
| `insert_before` | `before` 为选择器，`value` 为完整新对象 | 在匹配项前插入 |

例如将 `ai` 的默认地区改成 `jp`，同时保留服务和同阶段路由顺序：

```json
{
  "route": {
    "services": { "patch": [{ "id": "ai", "default_region": "jp" }] }
  }
}
```

`patch` 中的嵌套数组仍使用显式操作，例如 `rule_sets: {"append":["games"]}`。
`set` 和 `insert_before.value` 的内部数组则是完整数据，如 `rule_sets: ["games"]`。
`id`/`tag` 作为选择器不能重命名实体。按 `tag` 操作分组来源时，`set` 仍需提供完整
`tags` 数组，且 `patch`/`set` 后必须保留所选标签。例如：

```json
{
  "route": {
    "rule_sets": { "patch": [{ "tag": "games", "update_interval": "12h" }] },
    "services": {
      "insert_before": [{
        "before": { "id": "google" },
        "value": {
          "id": "custom", "name": "Custom", "default_region": "jp",
          "rule_sets": ["games"], "precedes_domestic_routes": true
        }
      }]
    }
  }
}
```

多种操作组合时固定按 `replace → append → remove → patch → set → remove_by_key → insert_before`
执行，每种操作内部按列表顺序执行。`patch`/`set` 不会创建不存在的项，新项使用 `append`
或 `insert_before`。选择键区分大小写；缺失、空白、类型错误、找不到目标、匹配不唯一、
未知字段、重复身份或无效引用均拒绝整个覆盖，不修改原 profile。标量数组不支持按键操作。

### 环境变量

除选择文件的 `BOXFORGE_Profile` 外，每个 `BOXFORGE_` 键都必须对应真实 profile
路径；用 `__` 分隔对象层级，键名不区分大小写。例如：

```bash
BOXFORGE_features__api__enabled=true \
BOXFORGE_dns__timeout=8s \
BOXFORGE_route__sniff__excluded_ports='{"replace":[22,3306]}' \
dotnet run --project src/BoxForge.Cli -- generate --platform Linux
```

值按目标字段的声明类型解析：字符串原样保留，包括空白、双引号以及 `123`、`true`
等文本，不需要额外添加 JSON 双引号。仅可空字符串将 JSON `null`（允许首尾空白）解释为清空：
`BOXFORGE_tuning__tcp_keep_alive=null` 和 `BOXFORGE_tuning__tcp_keep_alive_interval=null`
可取消平台默认值，平台层的同名键也适用；非可空字符串的 `null` 仍是字面量文本。
布尔值建议使用 `true`/`false`，
也接受大小写变体和首尾空白；数值使用 JSON 数字，时长可使用 `8s`。
可空的非字符串字段可使用 JSON `null`。对象覆盖使用 JSON 对象，数组覆盖使用整个操作 JSON 对象；
这些 JSON 内部的字符串仍须按 JSON 规则加双引号。所有值仍按目标字段类型和语义校验。
环境键也可指向 `platforms__Android__features__tailscale__enabled` 等平台层路径。
未知键及旧 `Tailscale__Enabled`、`TailscaleEnabled`、`Tailscale__AndroidEnabled`、
`TailscaleAndroidEnabled`、`SingboxApi__Enabled` 均拒绝，不能作为兼容别名。
同一平台的 Tailscale 开关统一为 `features.tailscale.enabled`；平台差异由平台层表达。

### 查看有效配置

`profile show --resolved [--platform Android|Linux|Windows|all] [--profile profile.json]` 输出纯 JSON：
省略 `--platform` 或传入 `all` 时输出根分区及 `platforms` 下各平台完整六分区快照；
传入单一平台时仅输出该平台的有效六分区快照，不含 `platforms` 字段。根与平台项均无 `version` 字段。
该输出用于观察与追溯，不是可直接重载的差异覆盖文件；其中数组是已解析的数据，
覆盖文件中的数组路径则要求操作对象；不支持 `profile diff` 或 JSON Schema。

## 地区 profile

`route.regions` 的完整实体为 `id`、`display_name`、`pattern`。
默认 ID 为 `us`、`jp`、`hk`、`sg`；ID 区分大小写，为以小写字母开头的
1～32 位小写字母、数字或连字符。追加地区示例：

```json
{
  "route": {
    "regions": { "append": [
      { "id": "tw", "display_name": "🇹🇼 TW", "pattern": "台湾|台灣|taiwan|TW[0-9]+" }
    ] }
  }
}
```

`pattern` 为 .NET 正则，大小写和文化无关，单次匹配最多 250ms；超时使整次转换失败。
JSON 中反斜杠需转义。地区匹配至少两个节点才生成 selector 和 AUTO；单个节点仍可
作为主组或服务组的默认目标。显示名不得含控制字符或首尾空白，生成 tag 不得与地区、服务或
固定保留 tag 冲突。移除地区前需同时处理 `main_default_region` 及服务的引用。

## 服务 profile

`route.services` 的完整实体须提供 `id`、`name`、`default_region`（可为 `null`），
以及 `rule_sets`、`domain`、`process_name` 中至少一个非空数组。任一条件命中即可。默认服务 ID 为 `ai`、`google`、`github`、
`spotify`、`games`、`premium`；ID 规则与地区相同。追加示例：

```json
{
  "route": {
    "services": { "append": [
      { "id": "custom-games", "name": "Custom Games", "rule_sets": ["games"],
        "default_region": "us", "precedes_domestic_routes": true }
    ] }
  }
}
```

服务引用的规则集不得重复，必须引用最终 `route.rule_sets` 的 tag；偏好地区须存在。
规则集同时参与查询前的 DNS 分类，不能引用 IP 专用的内置 `cnip`，与其他 tag 混用也会拒绝；
`cnip` 仍保留用于国内 IP 路由。自定义远程规则集应具有 DNS 查询前可匹配的分支，实际内容无法仅凭 tag 或 URL 离线判定，仍需由核心加载检查。
`ads` 不受此限制，但广告 DNS NXDOMAIN 和路由拒绝始终先于服务；仅靠 `ads` 匹配的流量会被前置广告规则遮蔽。
服务名是 selector tag，不得与其他有效标签冲突。`precedes_domestic_routes` 可省略，默认 `true`；
所有内置服务（含 Spotify、Games）均为 `true`。`true` 服务优先于国内 `cn`/`cnip` 路由，
`false` 服务位于国内路由之后，对 TCP、UDP 的所有端口一致生效，不开放任意阶段或绕过守卫。
DNS 池顺序同样为优先服务 → DOMESTIC（`cn` 域名）→ 普通 `false` 服务 → GLOBAL，各服务阶段保持列表顺序。
仅按 `cnip` 命中的目标无法在 DNS 查询前确定 IP 归属，不保证 DNS 查询出口总与业务出口相同。

### PREMIUM 分流

`🌐 PREMIUM` 合并 DustinWin 的 `media` 与 MetaCubeX 的海外社交、Reddit、Discord 规则。
DNS 和路由均先匹配 AI、Google、GitHub、Spotify、GAMES，再匹配 PREMIUM，最后判断国内直连。
例如 YouTube 与 Google 重叠时归 Google，Grok 与社交规则重叠时归 AI。
与国内规则重叠的媒体域名也会优先走 PREMIUM。

服务 `premium` 的 `default_region` 默认为 `us`。有多个美国节点时默认选择 `🇺🇸 US`，
只有一个时直接选择该节点，没有时跟随 `🚀 PROXIES`。
节点可以同时匹配多个分类，例如 `US ISP 01` 也会进入美国候选列表。
默认不创建 ISP 分组。需要时可通过 `route.regions.append` 添加。已自行追加 `premium` 的 profile 应改用 `patch`。

### 按进程分流

`process_name` 精确匹配本机进程文件名，适用于 Windows 和 Linux，不接受路径或通配符。
同名进程都会匹配。各服务阶段先按列表顺序匹配进程，再按列表顺序匹配域名和规则集。
无法识别进程时继续后续分流。私网直连、广告和自定义阻断、STUN 专用处理均在服务匹配之前。
进程名不参与 DNS 分类，纯进程组不增加 DNS 池，也不会自动放行 STUN。

Windows 默认将 `Warframe.x64.exe` 的普通公网流量及白名单公网 STUN 都交给 `🎮 GAMES`。
若要独立切换节点，可用以下覆盖将进程从原组移入纯进程组，白名单 STUN 会跟随进程分流。

```json
{
  "platforms": {
    "Windows": {
      "route": {
        "services": {
          "patch": [
            { "id": "games", "process_name": { "remove": ["Warframe.x64.exe"] } }
          ],
          "append": [
            { "id": "warframe", "name": "⚔️ Warframe", "default_region": "hk",
              "process_name": ["Warframe.x64.exe"] }
          ]
        }
      }
    }
  }
}
```

### 精确域名

服务可用 `domain` 补充精确域名。DNS 和路由在该服务原有优先级上匹配。
域名不包含子域，不接受通配符或 IP，服务内按大小写不敏感判重。
非空数组会占用内部 tag `service-<id>-domains`。

内置 AI 服务保留 MetaCubeX 的 `category-ai-!cn`，另按
[OpenAI 网络清单](https://help.openai.com/en/articles/9247338-network-recommendations-for-chatgpt-errors-on-web-and-apps)
补充 `cdn.workos.com`、`forwarder.workos.com`、`frontend-apps-multi-region.workos.com`、
`images.workoscdn.com`、`setup.workos.com`、`workos.imgix.net`。
其他应用访问这些共享主机也会匹配 AI。其余内置服务默认无补充域名。

例如在保留默认列表的同时追加一个主机：

```json
{
  "route": {
    "services": { "patch": [
      { "id": "ai", "domain": { "append": ["extra.example"] } }
    ] }
  }
}
```

将示例中的 `{"append":["extra.example"]}` 换成 `{"remove":["cdn.workos.com"]}` 可移除一项，
换成 `{"replace":[]}` 可清空补充列表。这不会排除远程规则集本身匹配的域名。

## rule-set 来源 profile

`route.rule_sets` 保留完整来源实体：普通数组 `tags`、`url`、`update_interval`。
它不是按单个 `tag` 合并的补丁。添加 Netflix 来源及服务：

```json
{
  "route": {
    "rule_sets": { "append": [
      { "tags": ["netflix"], "url": "https://rules.example.net/netflix.srs", "update_interval": "1d" }
    ] },
    "services": { "append": [
      { "id": "netflix", "name": "Netflix", "rule_sets": ["netflix"],
        "default_region": "us", "precedes_domestic_routes": false }
    ] }
  }
}
```

`rules.example.net` 为占位地址，需替换为实际二进制 SRS HTTPS 来源。
标签必须唯一且不与固定标签、有效地区或服务 tag 冲突；格式与地区 ID 相同。
URL 不得含用户信息、片段、未编码空白或控制字符，只允许路径或查询中的字面量
`{tag}` 占位符。多 tag 来源必须保留该占位符。更新间隔接受正 Go duration，
并额外支持 `d`（24 小时），如 `1d`；总时长不能超出 int64 纳秒范围。
规则源 URL 模板展开与更新时长归一化仅用于发射目标配置；profile 快照保留原始
URL 与时长文本，完整值覆盖和删除均使用这些原值，不比较发射后的规范化形式。
修改批量来源时应替换完整来源实体；不会自动拆组。内置广告/国内规则集以及服务
引用必须仍有效，不能通过删除来源留下悬空引用。

## 自定义域名阻断

`route.block` 只提供域名阻断，不接受自定义出站或任意规则动作：

- `domain`：精确域名。
- `domain_suffix`：域名本身及其子域名，不匹配相似前缀。
- `domain_wildcard`：完整域名通配符，`*` 匹配零个或多个字符，可跨越 `.`；大小写不敏感。

默认包含 `*pcdn*.biliapi.net`，以及 `mcdn.bilivideo.cn`、`mcdn.bilivideo.com`、
`szbdyd.com`、`mountaintoys.cn` 四个后缀。这是内置的 B 站 PCDN 阻断列表，不保证覆盖全部 PCDN，
也不保证客户端会切回主 CDN 或改善播放速度。

三个字段均沿用标量数组的 `append`、`remove`、`replace` 操作，可在文件、平台、请求和主机配置中覆盖。
例如追加阻断：

```json
{"route":{"block":{"domain_suffix":{"append":["custom.example"]}}}}
```

关闭全部自定义阻断时，清空三个数组；现有广告规则仍生效：

```json
{"route":{"block":{"domain":{"replace":[]},"domain_suffix":{"replace":[]},"domain_wildcard":{"replace":[]}}}}
```

值必须是无前后点的 ASCII 域名，标签最多 63 字符、全长最多 253 字符，国际域名使用 punycode；
不接受 IP、URL、空白或裸正则，只有 `domain_wildcard` 允许 `*`。通配符由程序转译为限定的 Go RE2，
DNS 与路由使用同一组匹配条件。三组同时为空时不生成自定义阻断规则。

DNS 阻断位于已有地址族／Tailscale 特殊处理和广告规则之后、各解析池之前，返回 NXDOMAIN；
路由阻断位于嗅探和广告规则之后、服务及国内分流之前，执行 reject。私网和 Tailscale 的既有优先级保留。
HTTPDNS 得到的 IP 只有在域名可由映射或嗅探取得时才能被域名规则匹配；ECH、缺失 SNI／Host、
嗅探排除端口或无法识别的协议都可能限制覆盖。更改阻断配置会自动改变 DNS 缓存身份。

## resolver profile

全局 `optimistic.enabled` 固定为 `false`，所有解析池仅使用正常 TTL 内的缓存，
不保留或返回过期答案。更换 DNS 配置会自动更换持久缓存命名空间。

当主解析器不可达导致域名节点连接失败时，设置 `dns.control_resolver` 后重新生成并加载配置。例如：

```json
{
  "dns": { "control_resolver": "DomesticSecondary" }
}
```

也可使用 `BOXFORGE_dns__control_resolver=DomesticSecondary`。仅接受 `DomesticPrimary`（默认）和
`DomesticSecondary`。此选择统一用于节点、DIRECT、Tailscale 默认解析及规则集和 Dashboard HTTP 客户端。
仅手动切换，不开启监听，不改变应用 DNS 分类或主备顺序。禁止绑定经代理的 resolver，以免循环依赖。
单独修改此选项不改变 `dns` 输出段和缓存身份。

`dns.resolvers` 是固定四角色命名对象，每个角色包含 `server` 和 `server_name`，支持直接稀疏覆盖，例如
`{"dns":{"resolvers":{"domestic_primary":{"server":"223.6.6.6"}}}}` 或环境变量
`BOXFORGE_dns__resolvers__proxy_primary__server=9.9.9.9`：

| 角色键 | 生成内部 tag | 固定角色 |
| --- | --- | --- |
| `domestic_primary` | `dns-direct-alidns` | 国内主解析器，默认控制面引导，直连 |
| `domestic_secondary` | `dns-direct-alidns-secondary` | 国内备用解析器，默认 AliDNS `223.6.6.6`，直连 |
| `proxy_primary` | `dns-proxy-cloudflare` | GLOBAL 主解析器及 DNS final，经主代理组 |
| `proxy_secondary` | `dns-proxy-google` | GLOBAL 备用解析器，经主代理组 |

国内主备默认分别使用 AliDNS `223.5.5.5` 和 `223.6.6.6`，TLS 名称均为
`dns.alidns.com`；两者属于同一服务商，不提供跨服务商冗余。
旧版数组形式的 `dns.resolvers` 与旧厂商 ID（`alidns`/`alidns-secondary`/`tencent`）不再兼容。
显式覆盖任意角色的地址和 TLS 名称均按覆盖值执行，同时保留既有生成 tag 与缓存命名空间约定。

每个服务另生成 `dns-service-{id}-cloudflare` 和 `dns-service-{id}-google`，
复用对应 resolver 的地址和 TLS 名称，连接出口为该服务选择组。

`server` 为规范单播 IPv4 字面量，允许私网/loopback，不接受域名、IPv6、URL、端口、
CIDR、非规范数字、`0.*` 或首段大于等于 224 的地址。
`server_name` 为 ASCII DNS 名称（国际域名使用 punycode），总长 1～253、每 label
1～63 字符，只允许字母、数字和内部连字符，不接受 IP、通配符、尾点或空白。
TLS 始终启用，不开放明文回退、任意 detour 或主备角色改变。
更换 resolver 地址或 TLS 名称只更新相应 DoH 端点，控制面及 HTTP client 仍绑定 `dns.control_resolver` 所选的 tag；
不为解析器地址生成客户端路由例外。内部国内 DoH 由各自 dialer 直连，不经过 TUN 客户端路由链。
配置和核心检查不证明远端可达、证书匹配或实际冷启动成功。

## 生成 tag 约定

订阅协议字段不是 BoxForge 环境配置。转换遵循“显式来源字段 → 精确映射 →
仅缺失时的调优 → 核心默认值”；任一无法等价表达的节点使整次转换失败，
不返回部分结果。Shadowsocks UoT 使用对象，v1 和 v2 均显式写版本；插件接受
Mihomo 的结构化选项，而非原始 SIP003 字符串。支持范围和限制见
[来源语义与调优优先级](architecture.md#来源语义与调优优先级)。

用户可见的 selector 和 URLTest 使用简短英文名称；内部 tag 使用 lowercase
kebab-case，并按对象用途区分。默认地区组如下，地区覆盖可修改或追加地区名称：

| 类型 | 固定 tag |
| --- | --- |
| 主 selector | `🚀 PROXIES` |
| 地区 selector | `🇺🇸 US`、`🇯🇵 JP`、`🇭🇰 HK`、`🇸🇬 SG` |
| 地区 URLTest | `🇺🇸 US AUTO`、`🇯🇵 JP AUTO`、`🇭🇰 HK AUTO`、`🇸🇬 SG AUTO` |
| 服务 selector | `🤖 AI`、`🔎 Google`、`🐙 GitHub`、`🎵 Spotify`、`🎮 GAMES`、`🌐 PREMIUM` |
| 直连 outbound | `DIRECT` |

内部基础设施 tag 如下：

| 类型 | 固定 tag |
| --- | --- |
| TUN inbound | `tun-in` |
| Tailscale endpoint / DNS | `tailscale`、`dns-tailscale` |
| 直连 DNS | `dns-direct-alidns`、`dns-direct-alidns-secondary` |
| 代理 DNS | `dns-proxy-google`、`dns-proxy-cloudflare` |
| 系统本地 DNS | `dns-local` |
| FakeIP DNS（所有模式均保留名称） | `dns-fakeip` |
| 服务 DNS | `dns-service-{id}-cloudflare`、`dns-service-{id}-google` |
| rule-set HTTP client | `http-ruleset-proxy` |
| 可选 Dashboard HTTP client | `http-dashboard-direct` |
| sing-box API service | `api` |

DNS evaluate/respond 的响应 tag 使用 `response-范围-优先级`：
`response-service-{id}-primary`、`response-service-{id}-secondary`、
`response-domestic-primary`、`response-domestic-secondary`、
`response-global-primary`、`response-global-secondary`。
并行模式的 A 查询另用独立响应 tag，在上述名称后追加 `-a`：
`response-service-{id}-primary-a`、`response-service-{id}-secondary-a`、
`response-domestic-primary-a`、`response-domestic-secondary-a`、
`response-global-primary-a`、`response-global-secondary-a`。
允许放行的 AAAA 查询同样使用独立 tag，后缀改为 `-aaaa`。
这些响应 tag 均按有效 profile 的服务 ID 生成为全平台保留名称。
内置规则集使用 BoxForge 语义 tag：`ads`、`ai`、`google`、`github`、`spotify`、`games`、`media`、`social`、`reddit`、`discord`、`cn`、`cnip`，可通过来源 profile 追加新 tag。外部文件名由来源映射决定，
不作为内部命名约定。

订阅中的真实节点保留来源名称。若节点名与任一有效地区或服务 tag、BoxForge 固定 tag、DNS 响应 tag
或 rule-set tag 冲突，整次转换会直接失败，不返回部分结果，也不会静默追加后缀。这样可以避免
订阅更新后 selector 引用或已保存选择发生漂移。

这些 selector tag 同时是 Clash API 使用的标识。更改 tag 会改变 Dashboard
保存选择时的身份；BoxForge 不提供旧名称别名或已保存选择的自动迁移。

## 其他代码固定值

| 内容 | 固定值 |
| --- | --- |
| Tailscale 状态目录 | `tailscale` |
| sing-box API 监听地址（启用时） | `127.0.0.1` |
| Dashboard 目录（启用时） | `dashboard` |

没有使用值的可选字段（`control_url`、`hostname`、`exit_node` 和
`exit_node_allow_lan_access`）不写入生成的 JSON，也不提供环境变量入口。

## Tailscale 运行说明

三个目标平台默认都生成一个 Tailscale endpoint。它复用 sing-box 已有的系统
VPN/TUN，不创建第二个系统 VPN 接口，并通过 `on_demand: true` 允许 endpoint
在无需使用时断开。登录状态保存在 `StateDirectory`，不会写入 `config.json`。

Tailscale 控制平面域名继承 `route.default_domain_resolver`，通过
`dns.control_resolver` 选择的直连解析器建立初始连接。默认解析器
默认以 IP 字面量 `223.5.5.5` 直连 AliDNS DoH，TLS `server_name` 为
`dns.alidns.com`；这两个值可通过[resolver profile](#resolver-profile) 覆盖。
它不调用系统解析器，也不经主代理组，避免明文
DNS 和冷启动循环依赖。

`features.tailscale.taildrop_directory` 可通过文件、平台层或统一环境键覆盖，默认按平台设置：

| 平台 | 生成值 | 运行时含义 |
| --- | --- | --- |
| Android | `Taildrop` | SFA 工作目录下的 `Taildrop`；不直接写入公共 Download 目录 |
| Windows | `$USERPROFILE\Downloads\Taildrop` | sing-box 在运行时展开当前进程账户的 `USERPROFILE` |
| Linux | `$HOME/Downloads/Taildrop` | sing-box 在运行时展开当前进程账户的 `HOME` |

Android 的相对路径以 sing-box 工作目录为基准。Windows 和
Linux 的环境变量属于运行 sing-box 的进程账户；由系统服务运行时，
它们不一定指向桌面登录用户。目标账户必须对展开后的目录具有写权限。

发送和管理文件需使用 sing-box 图形客户端、Dashboard 或 `sing-box api`，
并在 Tailscale 管理端启用文件共享。

[返回 README](../README.md)
