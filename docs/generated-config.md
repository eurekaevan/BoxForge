# 生成配置约定

本文记录内置 profile 的默认生成行为及 JSON 输出约定。平台参数、运行时开关与
策略可通过[统一 profile](configuration.md#统一-profile)覆盖。

## JSON 输出约定

输出层只省略 `null` 和空集合，不根据核心默认值删除字段，也不根据其他字段
推导并省略等价值。模型中已有的标量值均保留，包括空字符串、`false` 和 `0`；
规则、候选及 ALPN 列表保留原有顺序和重复项。

来源映射和 BoxForge 调优仍决定模型中有哪些值。未映射、未调优的可选字段可以
保持 `null` 并省略，因此这不表示生成配置已显式设置核心的全部默认值。
核心版本变化时仍需运行单元测试、三平台生成检查与官方核心验证。

## 平台差异

平台默认值来自内嵌的 `Configuration/default-profile.json`，由配置文档
`BoxForgeProfile` 叠加后解析成不可变的单平台 `ResolvedProfile`。CLI 的 `--profile` 和
`BOXFORGE_Profile` 均可覆盖平台参数，具体优先级见配置参考。
用户显式提供的节点参数优先于平台调优默认值，Tailscale 启用状态仍由
`features.tailscale.enabled` 及平台层覆盖控制；地址族使用有效 profile 的平台值。
DNS 顺序回退的首选超时取 `min(2s, dns.timeout)`，备用使用完整的单次查询超时。

每个平台都只生成一个 TUN inbound，不提供本地 SOCKS/HTTP mixed 入口。
TUN 固定启用 `auto_route`，DNS 模式显式输出 `dns_mode: hijack`。
DNS 主要由 TUN 自身机制处理；首条路由以 `inbound: tun-in`、`port: 53`、
`action: hijack-dns` 显式兜底 TCP/UDP 端口 53，不依赖 sniff 识别 DNS 协议。
`strict_route` 默认仅在 Linux/Windows 显式启用；指定版本 Android feature matrix
标记该能力未实现，因此省略。不生成 `set_system_proxy` 或
`platform.http_proxy`，因此不会由
sing-box 自动修改系统 HTTP 代理设置。

| 平台 | 默认差异 |
| --- | --- |
| Android | 不为代理出站写入 TCP keepalive |
| Linux | `auto_redirect: true`、`multi_queue: true`；代理出站使用 `tcp_keep_alive: 1m` 和 `tcp_keep_alive_interval: 30s`；地区 AUTO 探测周期 `1m` |
| Windows | 直连使用 `DIRECT`；代理出站使用 `tcp_keep_alive: 1m` 和 `tcp_keep_alive_interval: 30s`；地区 AUTO 探测周期 `1m` |

三个平台均不生成已弃用的 `stack`，由 sing-box 1.15 使用 sing-tun 自有 TCP/IP
栈；也不生成 `mtu`，由 sing-box 按目标平台和运行环境采用默认值。
Linux 显式启用 `multi_queue: true`，允许自有栈通过 TUN 多队列并行处理；
Windows/Android 省略该字段。实际吞吐收益尚未验证，可按
[对照实验](protocol-validation.md#linux-tun-多队列对照)方法测量。

所有平台直连规则统一使用 `DIRECT`，不为私网或国内目标生成额外的 L3 转发层，
也不生成 `bridge` outbound 或 `bypass` 规则。

TUN 默认 IPv6 地址为 `fd32:f937:4cd0:1::1/126`，可通过 `route.tun.addresses` 替换。
ULA 前缀由安全随机源一次生成并固定在内置 profile 中，三个平台共用；生成配置时不会重新随机选择。
该默认值降低与其他软件通用前缀碰撞的概率，不保证每个部署唯一；与已有网络冲突时应在部署 profile 中覆盖。
默认 `Ipv4Only` 为全局 IPv4：保留双栈 TUN 捕获，但 AAAA 查询无条件返回空答，
单道 `ip_version: 6` 拒绝无条件生效，位于 DNS 劫持之后、任何 DIRECT、Tailscale 或 sniff 之前。
直连和代理流量均不使用 IPv6，应用能否重试 IPv4 由应用自身决定。
覆盖为 `DualStack` 时不生成 AAAA 空答或 IPv6 拒绝规则，客户端 DNS、路由与代理控制面均保留双栈。
TUN 捕获地址本身不代表 IPv6 连通能力。
详见[地址族策略](routing-and-dns.md#dns-分类与控制面解析)。

源节点显式提供 `ip-version: ipv4` 时，仍保留该节点的 IPv4 解析约束：
仅 `DualStack` 下为该节点设置独立的 `domain_resolver`，绑定所选控制面解析器、
`strategy: ipv4_only` 并禁用 optimistic cache。省略该字段的节点继承平台策略；
`Ipv4Only` 下继承已有的全局控制面 IPv4 限制，不重复生成节点 resolver。其他 `ip-version` 值仍拒绝。

`route.tun.auto_redirect` 仅控制 TUN 的内核重定向实现，不改变路由规则或直连行为。
`auto_redirect: true` 支持 Linux 和 root Android；Android 需要 root 服务或 root shell，普通 VPN 客户端不支持。
Windows 的 `auto_redirect: true` 在 profile 校验时拒绝。
Windows、Android 默认 `auto_redirect` 为 `null`。

三个平台默认生成 Tailscale endpoint，并默认启用 `accept_routes: true` 和 `on_demand: true`（均可通过 `features.tailscale` 调整）。启用时，
`taildrop_directory` 来自有效平台 profile：默认 Android 使用
SFA 工作目录下的 `Taildrop`，Windows 使用
`$USERPROFILE\Downloads\Taildrop`，Linux 使用 `$HOME/Downloads/Taildrop`。环境
变量由目标机器上的 sing-box 在运行时展开。
TUN 的 Tailscale `preferred_by` 路由位于私网直连之前，保证通告子网优先走
Tailscale；未命中的私网地址仍按原策略走 DIRECT。

## DNS 与持久化缓存

- 默认启用 `route.block` 中的五条 B 站 PCDN 域名规则，分别生成 DNS NXDOMAIN 和嗅探后的路由 reject，
  位于广告规则之后、服务／国内分流之前。支持精确域名、后缀与限定通配符；
  覆盖方式及无域名／ECH 等限制见[自定义域名阻断](configuration.md#自定义域名阻断)。
- 所有 DNS `respond` 通过唯一 `match_response` 标签继承 evaluate 范围，不重复输出 `rule_set`；evaluate 和终止 SERVFAIL 仍保留分类范围。
- DNS 每次上游查询默认超时为 `3s`。Android 正常只查询首选 resolver，首选查询使用
  最多 `2s` 超时；A/AAAA 首选无有效地址时也会查询备用，非地址查询仍接受首选的空答或负答。
  Linux/Windows 同时查询两家，让含对应地址族地址的 `NOERROR` 响应竞速。
  地址查询双方均无地址时才依次接受
  primary、secondary 的空答或仅 CNAME 等 `NOERROR` 后备；非地址查询让最快的
  `NOERROR` 胜出。全局 `optimistic.enabled` 为 `false`，仅保留正常 TTL 缓存。
  NXDOMAIN 不参与竞速，双方没有 `NOERROR` 时依次接受 primary、secondary 的
  NXDOMAIN。两家都失败时明确返回 `SERVFAIL`；详见
  [DNS 分类与回退](routing-and-dns.md)。
- DNS 默认使用 `Ipv4Only`，设置 `dns.strategy = ipv4_only` 并让全部客户端 AAAA 查询在规则链首部返回空 `NOERROR`；
  覆盖为 `DualStack` 时不强制客户端 DNS 的解析地址族，各解析池均保留 AAAA，也不生成 AAAA 空答规则。
  缓存容量为 `4096`，启用 reverse mapping；全局 `optimistic.enabled` 为 `false`，
  所有解析只使用 TTL 内的缓存。
- `dns.address_mode` 默认 `RealIp`，生成内容与既有真实解析完全一致。
  设为 `FakeIp` 时增加 `type: fakeip` 的 `dns-fakeip` server，并在每个非国内解析池的
  `evaluate` 前生成 scoped 逻辑规则：仅 A/AAAA 且排除 `realip_domains`／
  `realip_domain_suffixes` 后路由到 FakeIP；`cn` 解析池保持真实 DNS。
  `Ipv4Only` 只下发 `inet4_range` 且 FakeIP 仅匹配 A，`DualStack` 同时下发
  `inet6_range` 并匹配 A/AAAA。地址池必须位于保留用途范围，且至少包含 1024 个可用地址；
  IPv6 仅允许基准测试保留范围 `2001:2::/48`，不使用普通私网 ULA。
  FakeIP 只匹配 A/AAAA，HTTPS/SVCB 等非地址查询仍走真实 DoH。
  本地域名后缀来自 `dns.local_domain_suffixes`（默认 6 个本地命名空间），通过 `type: local` 的 `dns-local` 交给系统 DNS，两种地址模式均生效；清空时省略 `dns-local`。
  自定义 RealIP 例外（`dns.fakeip.realip_domains`／`realip_domain_suffixes`，默认均为空）继续使用同池真实主备解析。没有非本地 RealIP 例外时（包括默认配置）省略不可达的非国内 A/AAAA 真实地址块，
  全局 FakeIP 规则仅有查询类型条件时直接输出普通规则。
  已获得合成地址的连接可能降低 `cnip` 纯 IP 规则的覆盖，
  详见[DNS 分类与回退](routing-and-dns.md#dns-分类与控制面解析)。
- 代理节点和 Tailscale endpoint 继承
  `route.default_domain_resolver`：使用 `dns.control_resolver` 选择直连角色（默认 `DomesticPrimary` → `dns-direct-alidns`，可改为 `DomesticSecondary` → `dns-direct-alidns-secondary`）、禁用 optimistic
  过期缓存。`Ipv4Only` 强制该 resolver 使用 `ipv4_only`，使节点连接、
  rule-set 下载等代理控制面不依赖 IPv6，其域名解析不进入 client DNS 分类规则；仅 `DualStack` 不强制。
  `Ipv4Only` 在生成时拒绝 IPv6 字面量代理节点；DIRECT 显式绑定同一 DNS tag，`DualStack` 使用 `prefer_ipv4`，`Ipv4Only` 保持 `ipv4_only`。
- rule-set HTTP client 显式使用代理控制面解析设置；Dashboard HTTP client 直连，按平台地址族解析（`DualStack` 下不强制 IPv4），两者均禁用 optimistic 缓存；
  Tailscale split DNS 也禁用 optimistic 过期缓存。
- `experimental.cache_file` 使用 `cache.db`，并通过 `store_dns` 持久化 DNS 缓存；
  `FakeIp` 模式同时设置 `store_fakeip`，`RealIp` 模式省略该字段。
- `cache_id` 是配置名、平台小写标识、生成的 DNS 模型和服务内嵌域名规则集的结构化 JSON 经 UTF-8 编码后的 SHA-256，输出 64 位小写十六进制。
  配置名保留原样：CLI 使用输入文件名去掉扩展名；
  平台标识为 `android`、`linux`、`windows`。
  同名、同平台且 DNS 配置和服务补充域名相同时稳定复用缓存，节点增减、排序、改名或元数据变化均不改变缓存身份；
  不同平台隔离。配置改名会更换身份，不同目录中的同名配置仍共享身份。
  更换 DNS 地址、TLS 名称、出口绑定、解析策略、`dns.address_mode`、FakeIP 地址池
  或 RealIP 例外域名会切换命名空间，不再复用旧 DNS 答案。
  从旧算法升级时会冷启动一次；命名空间还保存选择器状态，因此升级或 DNS 配置变化后可能恢复默认选择。
  旧缓存数据保留；已选择节点被删除或改名时，该项选择仍会失效。

## 出站与 rule-set

- Clash YAML 中的重复键会在解析阶段拒绝，不会以“后值覆盖前值”
  的方式静默改变节点字段。
- 每种已支持节点协议先检查自己声明的 source schema。未支持或无法分类的
  显式连接字段使整次转换失败，不返回部分结果。
  已知的 UI 元数据和确认无连接作用的值会被明确列为忽略项。
- 出站模型不携带 BoxForge 调优默认值。正式生成时仅对缺失字段填入
  `connect_timeout: 5s`、Linux/Windows TCP keepalive `1m`/`30s`，
  以及未指定跳端口间隔的 HY2 `hop_interval: 30s`、`hop_interval_max: 60s`。
  没有正显式带宽时才补 `bbr_profile: standard`；显式固定间隔不补随机上限。
  已有显式出站值不会被调优覆盖；Android 不注入
  桌面 keepalive。以上模型值均显式输出。
- AnyTLS 的 `idle-session-timeout`、下划线别名以及旧
  `idle-timeout` 输入统一生成官方 `idle_session_timeout`；纯数字输入按秒转换。
  `idle-session-check-interval` 使用同一正 Go duration 校验：最多 128 字符，
  不得超过 int64 纳秒上限或小于 1ns；Mihomo 原生值是整数秒，BoxForge 另外
  保留 duration 文本扩展。两端会话库均将不超过 5 秒的维护值恢复为 `30s`。
  `min-idle-session` 映射 `0..2147483647`，只保证保留数量映射，不声称两端
  会话池的过期时间刷新算法完全一致。`client-metadata` 保留空白、Unicode 与 `=`，
  拒绝 LF 和超过 65479 UTF-8 字节的值，避免 settings 注入及 uint16 frame 溢出。
  字段未提供时省略，不注入会话维护值或客户端身份；AnyTLS Reality 不支持。
- SS、Trojan、Hysteria2、AnyTLS 密码保留原始值，包括前后空白；只拒绝缺失或空字符串，
  不对认证材料做 `Trim()`。
- VLESS `packet-encoding`（兼容 `packet_encoding`）按锁定 Mihomo 的实际语义映射：
  只有精确小写 `packetaddr` / `packet` 使用 `packetaddr`；其他值（含空值、不同大小写、
  未知值）以及缺失字段均使用 XUDP，JSON 显式输出 `packet_encoding: xudp`。
  不支持的 `packet-addr` / `xudp` 独立来源字段仍拒绝。
- VLESS `flow` 按来源规则处理：UTF-8 少于 16 字节时不启用 flow；否则前 16 字节
  必须为 `xtls-rprx-vision`，后缀（例如 `-udp443`）不传递到目标。其他前缀在转换阶段
  明确拒绝；目标模型中的非标准 flow 由自动化官方核心检查覆盖。
  flow 和 packet encoding 的依据是锁定的
  [Mihomo VLESS constructor](https://github.com/MetaCubeX/mihomo/blob/88dcbf7f1614a67c3b36b848ee3592dfa92ada36/adapter/outbound/vless.go)。
- Reality 转换要求有效的 32 字节 Base64URL 公钥和显式 short ID。short ID
  可以为空，否则必须是最多 8 字节的偶数位十六进制字符串；错误会在节点转换阶段
  直接报告。还必须显式提供支持的 uTLS 指纹；VLESS 必须
  显式启用 `tls: true`，不会因存在 Reality 配置而隐式改变来源 TLS 设置。
- Hysteria2 显式 `up`/`down` 转为精确整数 Mbps；无法精确转换时拒绝。
  来源整数单位区分 bits/bytes；小数、`100 Kbps` 和溢出不会被截断为 Mbps。
  显式 `hop-interval` 为整数秒或范围，范围按来源排序、最小值不低于 5 秒，
  零值使用 `30s`；因此 `0-10` 和 `10-0` 均按锁定来源规则得到 `30s/30s`，
  `20s` 不是来源合法输入。固定间隔不注入随机上限；缺失时
  保留 BoxForge 的 `30s/60s` 调优，没有正显式带宽才补 `standard`。
  Gecko 保留独立密码及包大小，0 等价于缺失，默认 `512/1200`，有效范围为
  `1 <= min <= max <= 2048`，包大小仅可用于 Gecko。UDP MTU、握手超时、
  QUIC receive-window、Realm 拓扑和 HY2 uTLS 没有精确映射，仍明确拒绝。
- Shadowsocks 按锁定 Beta 的算法名校验，区分大小写。SS2022 使用标准 Base64 密钥，
  AES-128 每段解码后 16 字节，AES-256 和 ChaCha20 为 32 字节。仅 AES 支持冒号分隔的多段密钥。
  普通密码仍保留原始空白。可用 CLI `generate --core` 对实际产物执行核心检查。
- Shadowsocks UoT 使用对象形式：未指定版本或来源版本 0 使用 Mihomo 默认 v1，
  v1 和 v2 均显式输出 `version`。未启用时省略 UoT。
  插件只接受 Mihomo 结构化选项，不接受原始 SIP003 字符串；输出值按 SIP003 转义。
  `obfs` 的 HTTP/TLS 映射为 `obfs-local`，显式保留默认 host `bing.com`。
  仅支持上述 `obfs` 插件，`v2ray-plugin` 明确拒绝。来源没有 `network` 字段，
  因此不能将该字段转换为目标网络限制。
- 未支持的 TCP/TLS 选项（见下节）、AnyTLS disable-reuse
  以及不能精确传递的 Shadowsocks 插件配置
  当前均 fail-fast；详见[来源语义与调优优先级](architecture.md#来源语义与调优优先级)。
- 远程 rule-set 默认每天更新，通过默认 HTTP client `http-ruleset-proxy` 走代理下载。
  复用主组按 `route.main_default_region`（默认 `us`）规划出的初始默认目标：
  地区有多个节点时使用其默认 AUTO，只有一个节点时直接使用该节点；该地区无节点时
  复用主组的回退顺序。下载出口固定绑定该 AUTO 或节点，即使主组被手动切到
  `DIRECT`，rule-set 下载也不会随之改走直连。下载域名仍由
  所选控制面解析器直连解析，以免代理 DNS 成为冷启动依赖；
  `Ipv4Only` 设置 `ipv4_only`，`DualStack` 不强制解析地址族。
- 服务的补充域名生成内嵌规则集（默认仅 `service-ai-domains`），由 DNS 与路由共用，无需下载。
- 远程规则集来源与内部 tag 的映射如下；代码中的 DNS/route 引用只使用内部 tag，
  不依赖上游文件名。十二个远程 tag 均唯一声明，默认按 `1d` 更新；可通过
  [profile 显式数组操作](configuration.md#数组操作)替换完整来源实体，不自动拆分批量来源。
  URL 模板展开与更新时长归一化仅用于目标发射；profile 快照保留原始配置值，
  完整值叠加和 `remove` 按原始 URL、时长文本匹配，不按生成后的值匹配。

  | 来源 | 内部 tag → 文件名 | URL 基础路径 |
  | --- | --- | --- |
  | DustinWin release | `games→games.srs`、`media→media.srs`、`cn→cn.srs`、`cnip→cnip.srs` | `https://github.com/DustinWin/ruleset_geodata/releases/download/sing-box-ruleset/` |
  | MetaCubeX `sing` 分支 | `ai→category-ai-!cn.srs`、`spotify→spotify.srs`、`ads→category-ads-and-telemetry.srs`、`google→google.srs`、`github→github.srs`、`social→category-social-media-!cn.srs`、`reddit→reddit.srs`、`discord→discord.srs` | `https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/sing/geo/geosite/` |

  DustinWin 同名文件共用 `{tag}.srs` 模板；MetaCubeX 的文件逐项声明。
  AI 使用 MetaCubeX 的国外 AI 分类，Spotify 使用其明确域名集合；不额外叠加
  DustinWin 的关键词及独有条目。服务组名称、默认地区和 DNS 出口绑定保持不变。
  广告与遥测过滤的内部 tag 仍为 `ads`，使用 MetaCubeX 的
  `category-ads-and-telemetry`，替代 DustinWin 的 anti-AD 来源。该集合合并
  `category-ads` 与 `category-telemetry`，拦截广告、追踪及上游收录的软件遥测、
  错误报告和诊断域名；不代表覆盖所有软件遥测。不使用还包含服务商自身域名的
  `category-ads-all`。域名过滤仍可能误伤共享服务，不能保证零误拦。
  Games 使用 DustinWin 的 `games`，不限于单一游戏平台，并明确排除
  `games-cn`；具体覆盖范围由上游规则维护。
- `Ipv4Only` 下，全部 IPv6 使用原生 `ip_version: 6` 匹配，并在 DIRECT、Tailscale 和所有
  代理业务路由之前被拒绝。不生成仅供 mixed 域名目标使用的 `resolve` 和复检规则。
- TCP HTTP/TLS 嗅探排除 `21/22/2525/3306/5900`，避免这些端口上客户端等待服务器
  先发数据时产生嗅探超时等待；排除只作用于 sniff，不跳过任何后续分流或拒绝规则。
  其他端口继续使用 `300ms` 嗅探预算，保留 `8080/8443` 等非标准 Web 端口的
  域名识别能力。自定义端口上的静默客户端仍可能等待超时；将 Web 服务部署到
  上述排除端口时，只能依靠 DNS 映射等已有信息进行域名分流。
- 默认对未被前置规则处理的 UDP 流量同时嗅探
  QUIC 和 STUN，并拒绝未命中[白名单](configuration.md#stun-白名单)的 STUN；不根据 3478、3479、19302 或
  19303 等固定端口拒绝普通 UDP 流量。关闭 `privacy.block_stun` 后仅嗅探 QUIC，STUN 走普通分流。
- TCP、UDP 的所有端口均按优先服务 → 国内直连 → 普通服务 → 最终出口分流。
  UDP/443 不因端口统一拒绝，也不强制 QUIC 回退 TCP；已启用的 STUN 拒绝、广告以及 `Ipv4Only` 的 IPv6 拒绝仍生效。
  实际 QUIC/HTTP/3 可用性取决于所选代理和网络的 UDP 支持。

## TUIC v5

支持 Mihomo `type: tuic` 的 UUID/密码认证（TUIC v5）。`token` 属于 v4，
目标 sing-box 不支持，明确拒绝，不能把 v4 token 当作 v5 密码。
`uuid` 必须是标准 UUID，`password` 必填且保留原值及首尾空白；无密码时
请显式填写 `password: ""`，缺失/null 拒绝。端口为 1–65535。
TLS 始终启用，`tls` 可省略或为 true，显式 false/null 拒绝。

```yaml
proxies:
  - name: tuic-example
    type: tuic
    server: node.example.com
    port: 443
    uuid: "00000000-0000-4000-8000-000000000001"
    password: "replace-with-your-password"
    congestion-controller: cubic
    udp-relay-mode: native
    heartbeat-interval: 10000
    reduce-rtt: false
    alpn: [h3]
    skip-cert-verify: false
```

| 来源字段 | sing-box 输出与约束 |
| --- | --- |
| `uuid` / `password` | `uuid` / `password`，仅 v5 |
| `ip` | 可选 IPv4 连接地址覆盖；TLS 名称仍来自原 `server` 或 `sni` |
| `sni` / `servername` | `tls.server_name`，缺失时使用原服务器名称 |
| `alpn` | `tls.alpn`，缺失时输出 `["h3"]`；空列表拒绝，其他值保持顺序和重复项 |
| `skip-cert-verify` | `tls.insecure`；缺失时不主动跳过验证 |
| `disable-sni` | `tls.disable_sni`；true 时按 Mihomo 行为同时输出 `tls.insecure: true`，即使来源 skip-cert-verify 为 false |
| `reduce-rtt` | `zero_rtt_handshake`；缺失不主动启用；0-RTT 存在重放风险 |
| `congestion-controller` | `congestion_control`，支持 cubic / new_reno / bbr；缺失或空值沿用核心默认 cubic |
| `udp-relay-mode` | `udp_relay_mode`，native / quic；缺失或空值默认 native |
| `heartbeat-interval` | **32 位整数毫秒** → QUIC `keep_alive_period`；缺失、0 或负数采用源默认 10000ms，不接受 `10s` 等 duration 字符串 |
| `udp-over-stream` | `udp_over_stream`；启用时必须显式提供 `udp-over-stream-version: 2`，且不能指定非空 udp-relay-mode |
| `request-timeout` | 整数，TUIC v4 专用；v5 来源不使用，忽略，不映射为全局连接超时 |
| `fast-open` | 只接受 false/null；v4 Fast Open 的 true 不映射为 0-RTT |

`heartbeat-interval` 在固定 Mihomo 源码中设置的是 QUIC 保活，不是 TUIC
协议的 Heartbeat 数据报周期，因此不映射为目标 `heartbeat`；sing-box 自身的
TUIC Heartbeat 仍使用核心默认值。两端拥塞控制实现、连接池和 QUIC 默认值
并不完全相同，此转换不承诺性能或数据包行为完全一致。

`udp-over-stream` 的 Mihomo 默认版本是 1，sing-box 使用版本 2，所以开启时
必须显式选版本 2；该扩展要求服务端也兼容。关闭时版本 0/1/2 可接受但不输出。
`quic` 模式是 TUIC 原生的 QUIC 流中继，与 `udp-over-stream` 的额外协议不同。

可使用 BoxForge 的 `certificate` 服务端 PEM 扩展及叶证书 `fingerprint` 转换，
约束见下文。QUIC 不支持 uTLS / Reality；客户端私钥与 ECH 也未映射。
以下选项明确拒绝：`max-open-streams`、`max-udp-relay-packet-size`、`cwnd`、
`bbr-profile`、`recv-window-conn`、`recv-window`、`disable-mtu-discovery`、
`max-datagram-frame-size` 和 `network`，不将连接池限制误作 QUIC 流限制。
不支持的其他字段同样报错，不会静默丢弃。

固定实现证据及状态见[协议映射证据](protocol-mappings.md#tuic)；
官方说明：[Mihomo TUIC](https://wiki.metacubex.one/config/proxies/tuic/)、
[sing-box TUIC](https://sing-box.sagernet.org/configuration/outbound/tuic/)。

## TCP、TLS 与 Reality

VLESS 和 Trojan 只支持原生 TCP，`network` 可以省略或设为 `tcp`。
非 `tcp` 的 network 以及 `ws-opts`、`grpc-opts`、`http-opts`、`h2-opts`、
`xhttp-opts` 等旧传输选项明确拒绝；下划线别名同样拒绝，不能静默降级为 TCP。
生成的节点不包含 V2Ray `transport` 对象。VLESS 可使用明文 TCP 或显式启用
TLS，Trojan 始终启用 TLS；两者保留受支持的 uTLS 与 Reality 映射。

`alpn` 映射为 `tls.alpn`，保留有效顺序、重复项和值；缺失或空列表时省略，
不主动注入 ALPN。`sni`/`servername` 映射为 TLS server name，缺失时沿用
来源服务器名称。

`client-fingerprint` / `client_fingerprint` 只接受等价支持的 `chrome`、`firefox`、
`safari`、`ios`、`android`、`edge`、`360`、`qq`、`randomized`。空值或 `none`
使用普通 TLS，不输出 `utls`；不主动填入指纹。经典版本（`chrome120`、
`firefox120`、`safari16`）、`chrome_psk*` / `chrome_pq*` 历史别名及未知值明确拒绝，
避免目标无法启动或静默变成现代 Chrome。`random` 也拒绝，因为两端选择范围和分布不同。
对照来源为锁定的 [Mihomo 指纹实现](https://github.com/MetaCubeX/mihomo/blob/88dcbf7f1614a67c3b36b848ee3592dfa92ada36/component/tls/utls.go)
和 [sing-box 指纹实现](https://github.com/SagerNet/sing-box/blob/b609f959f57ce34416c51c7b87ce4a76f2e1df56/common/tls/utls_client.go)。

节点级 `certificate` 是 BoxForge 扩展：指定用于校验服务端的 PEM 证书，
映射到 `tls.certificate`，支持 PEM 字符串或 PEM 行字符串列表（按换行连接）。
仅允许独立成行的 `CERTIFICATE` 块及块间空白，可含多张证书。混入私钥或其他内容会拒绝整个节点。
缺失时省略；显式 null、空内容、无效证书、文件路径、未启用 TLS 或 Reality 组合均拒绝。
适用于 VLESS、Trojan、AnyTLS、Hysteria2、TUIC；不会自动开启 `skip-cert-verify`。
这与 Mihomo 同名字段的 mTLS 用途不同，不能直接导入其客户端证书配置。

TLS 仍拒绝 `name-cert-verify`、`private-key`，以及
ShadowTLS、Restls、JLS、tlsmirror、ECH；非空 VLESS encryption 和 Trojan
ss-opts 也不支持。name-cert-verify 不能映射为改变 SNI 的 server_name；mTLS
的路径/inline PEM、链与密钥处理未完成可靠转换。

### 证书指纹固定（fingerprint）

源节点的 `fingerprint` 映射为 `tls.certificate_sha256`，适用于 VLESS、Trojan、
AnyTLS、Hysteria2、TUIC。输入必须是整张叶证书 DER 的 SHA-256 十六进制字符串：
64 个十六进制字符，大小写均可，可带冒号及首尾空白；转换为 Base64 后输出单元素数组。
请在 YAML 中加引号，避免纯数字指纹被解析为数值。缺失时省略；显式 null、
空值、错误长度、非十六进制、列表及对象均拒绝。VLESS 必须启用 TLS。
`fingerprint` 不能与 `certificate` 或 Reality 同时使用。

**使用前必须确认指纹来自叶证书。** Mihomo 还能匹配中间/根证书指纹，
并在该分支校验证书链与名称；sing-box 此字段仅匹配叶证书。
BoxForge 无法从摘要判断证书层级，按叶证书转换，不会连接服务器或获取证书；
中间/根证书指纹即使格式正确也不受此转换支持，转换成功不代表连接可用。

叶证书 pin 替代普通 CA、名称和有效期校验，并非额外叠加校验；
只有指纹匹配才接受证书，证书更换后须同步更新指纹。
保留原有 `skip-cert-verify` 值，不主动开启它；指纹校验仍由目标核心执行。
`client-fingerprint` 是浏览器握手模拟，继续映射到 `tls.utls.fingerprint`，
与此证书指纹无关，也不能用 `certificate_public_key_sha256` 替代整张证书 hash。

示例（仅展示字段及编码，示例指纹不是实际服务器证书）：

```yaml
fingerprint: "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f"
```

```json
"tls": {
  "enabled": true,
  "server_name": "node.example.com",
  "certificate_sha256": ["AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8="]
}
```

该字段自 sing-box 1.15.0 引入，当前锁定核心已支持；
旧核心（例如 1.14.x）不可使用。参考
[Mihomo fingerprint](https://wiki.metacubex.one/config/proxies/tls/#fingerprint) 和
[sing-box certificate_sha256](https://sing-box.sagernet.org/configuration/shared/tls/#certificate_sha256)。

### 源码依据与验证边界

各协议及共享 TLS 的来源/目标解释与固定 revision 链接保存在
[协议映射数据表](data/protocol-mappings.json)，由脚本生成[证据参考](protocol-mappings.md)。
表中 ID 仅用于文档和测试；内部 IR 保存解释后的值，仅在校验确需区分缺失与显式 null 时保留显式标记，
不携带来源字段路径或规则 ID。
六个协议统一通过 Schema 校验与协议解释钩子构建中立节点；目标发射不读取证据表。

研究基线：Mihomo Meta `88dcbf7f1614a67c3b36b848ee3592dfa92ada36`，
sing-box `1.15.0-alpha.8` / `b609f959f57ce34416c51c7b87ce4a76f2e1df56`。
<!-- BEGIN GENERATED:core-baseline -->
当前最低支持与资格验证核心为官方 sing-box `1.15.0-beta.1`，
revision `f2f39e661e5cdc0afa08e5b5a35a2b8a0b736798`。版本、revision 与归档摘要统一来自
[核心锁定数据](data/sing-box-core.json)；不代表验证了所有后续版本或定制构建。
<!-- END GENERATED:core-baseline -->
上述固定源码研究与当前核心检查的证据用途不同，不能以核心检查通过替代源码语义对照。
官方 Mihomo [TLS](https://wiki.metacubex.one/en/config/proxies/tls/) 文档与固定源码交叉核对：

- Mihomo [VLESS](https://github.com/MetaCubeX/mihomo/blob/88dcbf7f1614a67c3b36b848ee3592dfa92ada36/adapter/outbound/vless.go)、
  [Trojan](https://github.com/MetaCubeX/mihomo/blob/88dcbf7f1614a67c3b36b848ee3592dfa92ada36/adapter/outbound/trojan.go)、
  [证书链 pin](https://github.com/MetaCubeX/mihomo/blob/88dcbf7f1614a67c3b36b848ee3592dfa92ada36/component/ca/fingerprint.go)。
- sing-box [TLS 客户端与 leaf pin](https://github.com/SagerNet/sing-box/blob/b609f959f57ce34416c51c7b87ce4a76f2e1df56/common/tls/std_client.go)。

源码对照与本地 sing-box 回环提供不同层次的证据，均不能代替真实服务端和设备验证。
完整命令与 fixture 覆盖见[协议验证边界](protocol-validation.md)。

## sing-box API

<!-- BEGIN GENERATED:api-setting -->
API 默认 `features.api.enabled = false`。将该键设为 `true`
（环境变量 `BOXFORGE_features__api__enabled=true`）后，顶层增加一个仅监听
`127.0.0.1` 的 `api` service（默认端口 `9090`，可通过 `features.api.listen_port` 调整），并启用工作目录下的 `dashboard`。
<!-- END GENERATED:api-setting -->
Dashboard 下载使用独立的 `http-dashboard-direct` 直连 HTTP client；允许的浏览器
origin 被限制为同端口的 `127.0.0.1` 与 `localhost`，
`access_control_allow_private_network` 保持
`false`。禁用时顶层 `services` 字段完全省略。

## 节点与分组

- 同一地区至少命中两个节点时，同时生成地区 selector 和对应的地区 AUTO：
  `🇺🇸 US AUTO`、`🇯🇵 JP AUTO`、`🇭🇰 HK AUTO`、`🇸🇬 SG AUTO`、`🏠 ISP AUTO`。
  地区 AUTO 只测试该地区真实节点；地区 selector 保留逐节点人工选择，并默认
  选择自己的 AUTO。
- 地区 URLTest 显式设置探测 URL `https://www.gstatic.com/generate_204`、
  `tolerance: 50`、`idle_timeout: 30m` 和 `interrupt_exist_connections: false`，
  因此 AUTO 切换不主动中断已有连接。Linux/Windows 使用 `interval: 1m`，
  Android 使用 `interval: 3m`。缩短周期用于更及时地发现节点延迟变化，
  不保证单连接提速。现有 selector 继续生成 `interrupt_exist_connections: true`。
- 主 `🚀 PROXIES` selector 依次保留地区组、单个节点和 `DIRECT` 的人工
  选择能力，不生成跨地区的全局 URLTest。默认选择 `route.main_default_region`
  对应的地区组（内置为 `🇺🇸 US`）；该地区仅有一个节点时直接选择该节点。
  该地区没有节点时，依次回退到首个已生成地区组、首个真实节点和 `DIRECT`。
- AI、Google、GitHub、Spotify 和 PREMIUM 服务组在美国地区组存在时默认选择它；
  Games 优先选择香港。偏好地区仅有一个 leaf 时直接选择该节点，
  零个 leaf 才回退主代理组；偏好定义仅来自 `route.services`。
  Service selector 不直接引用地区 AUTO，而由地区 selector 默认到 AUTO。
  单个 US 与多个 JP 并存时，主组和偏好 US 的服务均默认选择 US 节点。
- `precedes_domestic_routes` 默认 `true`，所有内置服务均先于国内路由；显式设为 `false` 才移到国内路由之后。
  每个阶段先匹配进程，再匹配域名和规则集。Windows 默认将 `Warframe.x64.exe` 路由到 Games。
  纯进程组不创建 DNS 池。服务域名和规则集同时生成查询前 DNS 分类，禁止引用内置 IP 专用 `cnip`，包括与其他 tag 混用；自定义集内容仍需由核心加载检查。
  `ads` 仍可引用，但广告 DNS NXDOMAIN 和路由拒绝先于任何服务，不能通过服务声明绕过。
  DNS 同步按优先服务池 → DOMESTIC（`cn` 域名）→ 普通服务池 → GLOBAL 排列，服务阶段各自保留列表顺序。
  DNS 查询前无法确定仅按 `cnip` 匹配的目标 IP 归属，因此不保证 DNS 查询出口总与业务出口相同。
- 真实代理节点保留订阅名称，但不得与 BoxForge 固定分组、内部基础设施、DNS
  响应或 rule-set tag 冲突；冲突会在平台规划阶段以 `IR009` 报错，不自动改名。

[返回 README](../README.md)
