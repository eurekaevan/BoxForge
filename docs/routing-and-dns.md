# DNS 与路由优先级

sing-box 规则顺序会直接改变行为，因此 BoxForge 将生成顺序视为可测试的公开约定。
本文记录内置 profile 的默认输出顺序，便于修改规则时评估优先级影响。
平台参数、服务及策略可通过[统一 profile](configuration.md#统一-profile)覆盖；阶段顺序保持不变。

## 路由规则顺序

以下按 `SingboxRouteEmitter` 固定展开的阶段列出实际执行顺序。修改路由规则时，
需同步维护本节说明。IPv6 守卫仅在 `Ipv4Only` 下无条件生效；`DualStack` 不生成 IPv6 拒绝规则；
Tailscale 阶段仅在对应平台启用 Tailscale 时生成规则；最终出口由 `route.final` 指定。

1. **`DnsHijack`**：以 `inbound: tun-in` 和 `port: 53` 兜底劫持 TCP/UDP DNS；主要入口是 TUN 自身的 `dns_mode: hijack`，不依赖后续 sniff 的协议识别。
2. **`Ipv4OnlyGuard`**（在 `DnsHijack` 之后）：仅 `Ipv4Only` 生成，以全局 `ip_version: 6` 拒绝全部 IPv6，先于 Tailscale、DIRECT 和 sniff。
3. **`Tailscale`**（启用 Tailscale 时，在 `Ipv4OnlyGuard` 之后）：路由 endpoint 声明为首选的目标，优先于私网直连。
4. **`Sniff`**（在 `Tailscale` 之后）：依次嗅探 TCP HTTP/TLS 与 UDP QUIC/STUN；TCP 跳过 FTP、SSH、备用 SMTP、MySQL、VNC 端口 21/22/2525/3306/5900，继续后续路由，8080/8443 仍嗅探。
5. **`BlockStunAndDomains`**（在 `Sniff` 之后）：依次拒绝未命中[白名单](configuration.md#stun-白名单)的 UDP STUN、ads 和 `route.block` 自定义屏蔽域名。
   Windows 内置白名单仅含星际战甲进程 `Warframe.x64.exe`，默认使用 `Route`，私网直连，公网按进程跟随 `🎮 GAMES` 组。
   命中项通过 ads 和自定义阻断后，`Proxy` 或 `Direct` 在私网直连之前指定出口，`Route` 继续后续分流。
   `Proxy` 无可用代理目标时仍拒绝 STUN。
6. **`PrivateDirect`**（在域名阻断之后）：直连私网地址；已有域名信息的私网目标也先执行广告和自定义域名阻断。
7. **`PriorityServices`**（在 `PrivateDirect` 之后）：按列表顺序路由 `precedes_domestic_routes: true` 的服务；该字段默认 `true`，内置 AI、Google、GitHub、Spotify、Games、PREMIUM 均在此阶段。
8. **`DomesticDirect`**（在 `PriorityServices` 之后）：依次按 cn、cnip 直连国内目标，TCP、UDP 的所有端口使用相同优先级。
9. **`OtherServices`**（在 `DomesticDirect` 之后）：按列表顺序路由显式设置 `precedes_domestic_routes: false` 的服务；默认没有此阶段。
10. **`FinalOutbound`**（在 `OtherServices` 之后）：未命中规则的流量使用 route.final 的 🚀 PROXIES；不额外生成 catch-all 规则。

两个服务阶段各自先按服务顺序匹配进程，再按服务顺序匹配规则集和精确域名。
Windows 默认将 `Warframe.x64.exe` 的普通公网流量交给 `🎮 GAMES`，进程识别失败时继续后续匹配。

所有平台的直连规则统一使用 `DIRECT`，不生成额外的 L3 转发层。
`route.tun.auto_redirect` 仅控制 TUN 的内核重定向实现，不改变路由顺序或匹配结果；
它支持 Linux 与 root Android，普通 Android VPN 客户端不支持，Windows 启用时校验拒绝。

全平台仅生成 TUN inbound，不生成 mixed 入口及其专用的域名解析和解析后复检规则。

嗅探覆盖提前放行路径之外的大多数 TUN TCP 和 UDP，发生在业务分流之前。
`route.sniff.timeout` 默认为 `300ms`，表示嗅探的超时预算，并非每条连接固定增加
300ms；能快速识别或结束嗅探的连接可提前继续，等待数据或识别的连接则可能增加首包等待。
该预算也不代表连接建立的总耗时上限。参见官方 [sniff 说明](https://sing-box.sagernet.org/configuration/route/rule_action/#sniff)。

锁定核心已自动跳过 25、465、587、110、995、143、993。默认排除 2525 可避免非标准 SMTP
等待服务端问候语时的额外延迟。若该端口运行 Web 服务，可使用 `{"route":{"sniff":{"excluded_ports":{"remove":[2525]}}}}` 恢复嗅探。
`privacy.block_stun: false` 仅移除 UDP 的 STUN 嗅探与拒绝，保留 QUIC 和后续分流。

可通过统一 profile 调整 `route.sniff.timeout`；`route.sniff.excluded_ports` 仅排除 TCP
目标端口，不影响 UDP QUIC/STUN 嗅探。缩短预算或增加排除端口可能降低协议和域名识别率，
进而影响依赖嗅探结果的分流；仅保留常见 Web 端口也会遗漏非标准端口上的 HTTP/TLS。
评估调整时应分别测量快速识别、无法识别和等待服务端先发数据的连接，不能从配置值推导固定延迟。
国内公网 IP（`cnip`）也保持在嗅探之后直连，以先完成 STUN/广告拒绝和相应的服务优先级匹配；
普通 UDP 数据包可在嗅探器判定不匹配后立即继续，分片 QUIC 等需要更多数据时才可能继续等待。

对业务分流而言，核心优先级是：

```text
IPv6 早期拒绝 → Tailscale → 嗅探 → STUN／广告／自定义域名拒绝 → 可选的 STUN 白名单出口 → 私网直连 → 优先服务 → 国内目标 → 普通服务 → 最终代理
```

`Ipv4Only` 下，单道 IPv6 拒绝位于 Tailscale 和全部直连及代理路由之前，确保业务流量只处理 IPv4 目标。
`DualStack` 不生成早期或按类别的 IPv6 拒绝，IPv6 目标按普通 DNS 与路由规则处理。

## DNS 分类与控制面解析

每个目标最终配置中的 `dns.address_family` 决定地址族；
内置 JSON 为 Linux、Windows、Android 均设置 `Ipv4Only`（全局 IPv4）。该策略生成
`dns.strategy = ipv4_only`、最前面的全局 AAAA 空 `NOERROR`，以及 DNS 劫持之后的单道
IPv6 reject；该守卫也覆盖字面量 IPv6 和不经 sing-box DNS 的连接，直连与代理流量都不使用 IPv6。
通过 `platforms.<平台>.dns.address_family` 可覆盖为 `DualStack`。`DualStack` 不生成上述
AAAA 阻断和 IPv6 reject，DNS 与控制面解析策略也随之切换，客户端 DNS、直连与代理控制面均保留双栈。

DIRECT 出口显式绑定所选控制面解析器（默认 AliDNS），并禁用 optimistic 过期缓存。`DualStack` 下，
其域名拨号使用 `prefer_ipv4`，保留 IPv6 候选；`Ipv4Only` 下为 `ipv4_only`。
此偏好不修改应用收到的 DNS 答案，也不会将已经确定的 IPv6 目标自动转换为 IPv4。
它只在核心以域名进行直连拨号时生效，不能保证 TUN 流量的地址族回退。
代理节点和控制面 HTTP client 的解析策略不受此偏好影响。

控制平面域名由 `route.default_domain_resolver` 解析：使用 `dns.control_resolver`
选定的直连解析器（默认 `DomesticPrimary` → `dns-direct-alidns`，可手动切到 `DomesticSecondary` → `dns-direct-alidns-secondary`）、随平台地址族选择的策略（`Ipv4Only` 使用 `ipv4_only`，
`DualStack` 不强制地址族）、`disable_optimistic_cache = true`。
代理节点和 Tailscale endpoint 继承该设置；rule-set HTTP client 显式绑定相同解析策略。
DIRECT 显式使用上述 `prefer_ipv4`／`ipv4_only` 绑定。Dashboard HTTP client 直连，按平台地址族解析，
`DualStack` 下不强制 IPv4；所有这些绑定均禁用 optimistic 缓存。节点域名不加入 client DNS 规则。
`Ipv4Only` 让节点域名连接和 rule-set 下载等代理控制面不依赖 IPv6，并拒绝 IPv6 字面量代理节点。
来源节点显式的 `ip-version: ipv4` 约束
仅在 `DualStack` 下使用独立节点 resolver，在 `Ipv4Only` 下继承全局控制面 resolver。
所选 tag 的 IP 和 TLS 名称可通过 [resolver profile](configuration.md#resolver-profile)
覆盖；连接仍使用 IPv4 字面量直连，引导不依赖系统 DNS 或代理 DNS。
内部国内 DoH 由各自 dialer 直接建立连接，不经过 TUN 客户端路由链；
解析器地址不生成客户端直连例外，应用访问这些地址仍按普通路由规则处理。

`dns.address_mode` 默认为 `RealIp`，此时 DNS 分类只使用真实解析池。选择 `FakeIp` 时，
非 DOMESTIC 的每个解析池会在原有 `evaluate` 规则前增加一条 `route` 动作规则：
解析池范围 AND A/AAAA AND NOT RealIP 例外 → `dns-fakeip`。因此优先服务仍先于 `cn`，
普通服务和全局池位于 `cn` 之后，DOMESTIC 永不生成 FakeIP 规则。
命中该规则的查询直接获得合成地址，不再发起真实 DNS 查询；例外域名和非 A/AAAA 查询
跳过 FakeIP 规则，继续进入同一解析池原有的真实主备解析。例外只排除 FakeIP，
不会把服务域名改交给 AliDNS，也不改变服务优先级。固定本地命名空间在分类前交给系统 DNS，见下文。
没有非本地 RealIP 例外时（包括默认配置），非国内池省略不可达的真实 A/AAAA 地址块，保留非地址查询；
全局 FakeIP 规则只有查询类型条件时直接输出普通规则，不包装单条件逻辑规则。
`FakeIp` 下 FakeIP DNS server 位于 HTTPS resolver 之后、Tailscale DNS 之前；
`inet6_range` 仅在 `DualStack` 输出，`Ipv4Only` 的 AAAA 空 `NOERROR` 仍是首条规则，
FakeIP 查询条件在 `Ipv4Only` 下仅为 A，`DualStack` 下为 A/AAAA。
`experimental.cache_file.store_fakeip` 只在 `FakeIp` 模式启用。
FakeIP 地址池必须位于保留用途范围并至少包含 1024 个可用地址（IPv4 `/21`、IPv6 `/117`
或更短前缀），否则锁定内核的地址分配会回绕并覆盖旧映射。
IPv4 仅允许 `198.18.0.0/15`，IPv6 仅允许 `2001:2::/48`；合成地址限定在
基准测试保留范围，不使用普通私网 ULA `fc00::/7`。
HTTPS/SVCB（Type 65）等非地址查询不命中 FakeIP，继续走真实 DoH 以保留 ALPN、ECH；
若客户端优先使用 HTTPS 记录中的 `ipv4hint`，可能改用真实 IP 连接。
`dns.local_domain_suffixes`（默认 `home.arpa`、`internal`、`lan`、`local`、`localdomain`、`localhost`）交给系统本地 DNS `dns-local`，
在 `RealIp` 和 `FakeIp` 下均不进入公网 DoH 或 FakeIP；清空该列表时省略 `dns-local`。局域网名称能否解析取决于系统及其上游；
`type: local` 不等于 BoxForge 提供 mDNS 服务。自定义 RealIP 例外仍按所属解析池处理。
已获得合成地址、尚未由核心还原域名的连接可能失去 `cnip` 的纯 IP 判断依据；
BoxForge 首版保留 `cnip` 规则且不增加无条件 `resolve`，因此 `cnip` 分流不作为 FakeIP 模式的完整保证。
锁定核心在执行路由规则前恢复当前 FakeIP 地址池的映射；记录不存在时直接返回错误，
不会把该地址交给最终代理，因此无需追加路由层 reject。此保证只覆盖当前配置的 FakeIP 范围；
更换地址池后仍被应用持有的旧范围地址不属于当前 store 的识别范围。
参见[锁定核心的路由实现](https://github.com/SagerNet/sing-box/blob/f2f39e661e5cdc0afa08e5b5a35a2b8a0b736798/route/route.go)。

client DNS 依次分类：

1. 仅 `Ipv4Only` 下，所有 AAAA 查询返回空 `NOERROR`，包括 Tailscale 查询。
2. 启用 Tailscale 时，`preferred_by` 命中的 MagicDNS 和 split DNS 交给
   `dns-tailscale`，禁用 optimistic 缓存；`Ipv4Only` 下位于 AAAA 空答规则之后。
3. `ads` 返回 `NXDOMAIN`，随后 `route.block` 的自定义域名阻断也返回 `NXDOMAIN`。
4. `dns.local_domain_suffixes`（非空时）交给 `dns-local` 系统解析器。
5. 从有效 profile 的 `route.services` 仅为有规则集或精确域名的服务生成独立 pool，先处理 `PrecedesDomesticRoutes` 为真的服务；
   该字段默认 `true`，内置 AI、Google、GitHub、Spotify、Games 和 PREMIUM 均通过自己的服务选择组解析，优先于 `cn`。
6. `cn` 进入 DOMESTIC pool。
7. 处理 `PrecedesDomesticRoutes` 为假的普通服务 pool；同时命中 `cn` 的域名已在前一步进入 DOMESTIC。
8. 其余查询进入 GLOBAL pool。

DNS 与业务路由均按优先服务 → 国内 → 普通服务排序，各服务阶段保留列表顺序；
自定义域名阻断在这些分类之前执行：DNS 在广告规则之后，业务路由在嗅探和广告规则之后。
Tailscale 的前置路径保留；私网直连在域名阻断之后。没有可用域名的直连 IP 无法保证被域名阻断覆盖。
同时命中多个同阶段服务时采用最先匹配的服务，TCP、UDP 的所有端口使用相同优先级。

## Resolver pool 响应语义

DOMESTIC 的首选为直连 AliDNS `223.5.5.5`、备用为直连 AliDNS `223.6.6.6`，
TLS 名称均为 `dns.alidns.com`；主备属于同一服务商，不提供跨服务商冗余。
备用使用角色 `domestic_secondary` 和内部 tag `dns-direct-alidns-secondary`。
GLOBAL 的首选为经主代理
Cloudflare、备用为经主代理 Google。每个服务池也使用 Cloudflare 和 Google，
但两者的连接出口均为该服务的选择组，跟随服务组的手动切换；选择 DIRECT 时 DNS 也直连。
运行时手动切换出口不会自动刷新已有答案，旧答案仍可能在正常 TTL 内复用；
重新生成时 DNS 段发生变化会更换持久缓存命名空间，详见[缓存身份](generated-config.md#dns-与持久化缓存)。
仅按 `cnip` 命中的目标无法在 DNS 查询前确定 IP 归属；DNS 按域名分类，路由还会匹配目标 IP，
因此不保证 DNS 查询出口总与业务出口相同。
解析出口对齐不能保证 CDN 最优；并行模式比较 DNS 响应速度，不探测答案中服务器的连接速度。
DNS 构建器从本次编译的 `ResolvedProfile.Dns` 读取
`SelectionMode`：默认 Android 使用 `SequentialFallback`，Linux/Windows 使用
`ParallelFastest`。

顺序回退模式（默认 Android）先 `evaluate` primary（默认 `timeout: 2s`）。A 和允许放行的
AAAA 查询先要求对应地址族的有效地址；若 primary 返回空 `NOERROR`、仅 CNAME、
`NXDOMAIN` 或查询失败，再查询 secondary，并优先接受其有效地址。双方均无有效地址时，
依次接受 primary/secondary 的 `NOERROR` 后备，再依次接受 primary/secondary 的 `NXDOMAIN`，
否则返回 `SERVFAIL`。非地址查询仍先接受 primary 的 `NOERROR` 或 `NXDOMAIN`，
不因空答额外查询 secondary。secondary 继承全局 `dns.timeout`（默认 `3s`）；
primary 健康且答案可用时只产生一个上游请求。两家都不响应时，顺序预算可能累计至
约 `2s + 3s`；这不是整条连接的总超时。

并行模式（默认 Linux/Windows）先连续执行两个 `evaluate`，让 primary 和 secondary 并行查询。
A 和允许放行的 AAAA 查询分别进入独立的地址池，两条 `NOERROR` `respond`
同时要求响应中有对应地址族的地址（A 为 `ip_cidr: 0.0.0.0/0`，AAAA 为 `::/0`）
并启用 `race: true`。全局禁用 optimistic 缓存，避免过期空答案抢赢。最快含地址的响应
立即提交，空 NOERROR、仅 CNAME 或仅附加区地址不能抢赢。所有 `respond`（包括非竞速后备）
均通过唯一的 `match_response` 标签继承前面 evaluate 的分类范围，不重复携带 rule-set；
地址竞速的 IP 条件也因此不会与域名 rule-set 形成 OR 组合。evaluate 和终止 SERVFAIL 仍保留范围条件。
仅 CNAME 仍可作为后备返回，不被改写为失败。

两条地址竞速均未命中后，依次接受 primary/secondary 的 NOERROR 后备，再依次
接受 primary/secondary 的 NXDOMAIN。地址池以同 scope 的 SERVFAIL 结束，
不会进入后续通用池重复查询。HTTPS、SVCB、MX 等非地址查询保持原有 NOERROR
竞速，不要求响应含 IP；`Ipv4Only` 下 AAAA 在进入池前已返回空答，
`DualStack` 下正常进入地址池。

通用池不限制查询类型，TXT、PTR、SRV 和其他类型也按相同规则处理。
非地址查询的空 `NOERROR` 是有效结果，可以先于另一侧的非空答案返回；不会因此请求其他分类。
锁定核心在 `Ipv4Only` 下会移除 HTTPS 答案中的 `ipv6hint`，保留 ALPN 和 `ipv4hint`；
`DualStack` 下保留两类地址提示。

非地址查询的 NXDOMAIN `respond` 同样不启用 race，等待未决的 NOERROR 竞速。
每次上游查询的默认超时来自 `dns.timeout`，默认 `3s`：快负答或空答与
另一侧不响应的组合仍可能等满该预算。这是保留有效结果优先的代价。较短预算也可能在弱网或首次 DoH 建连时增加失败；
可通过 profile 覆盖 `dns.timeout`，实际延迟与成功率需要真实网络测量。

该预算也覆盖代理拨号与 DoH TLS 握手；默认 `3s` 为代理冷启动留出余量，
并非每次查询固定等待。顺序首选的超时取 `min(2s, dns.timeout)`，地址与非地址查询一致。
固定核心在 DoH 交换超时后会重置连接池，不能依赖已超时的连接在后台预热；
超时失败不作为域名负答案缓存，后续查询仍可重新尝试。

每个 pool 最后都有同 scope 的 `predefined SERVFAIL`。双方传输失败、超时、
SERVFAIL 或 REFUSED 时在本 pool 终止，服务和 CN 不会穿透到后一分类。
`dns.final = dns-proxy-cloudflare` 仅为异常兜底，正常 client 查询由各自 pool
结束。

正常 TTL 缓存和 reverse mapping 保留；缓存容量来自 `dns.cache_capacity`
（默认 4096）。全局 `optimistic.enabled` 为 `false`，过期缓存不会保留或返回，
解析池的 evaluate 不再逐查询重复该策略。缓存过期后需要等待上游，无法立即使用旧答案兜底；
正常 TTL 内的正答和负答仍可复用。控制平面解析和 Tailscale split DNS 继续显式设置
`disable_optimistic_cache: true`，作为防御性声明。

生成校验器检查 `dns.final`、DNS 规则的 `server` 和 `rule_set` 引用。
DNS `preferred_by` 引用 DNS server，而不是路由 outbound/endpoint；当前
模型只有 Tailscale DNS server 支持这种匹配，HTTPS DNS 不支持。
`match_response` 必须引用同一规则列表中已出现的命名 `evaluate`，不允许
向后引用、引用自身或重复定义响应标签。响应标签与 DNS server、rule-set
标签使用独立命名空间，按大小写精确匹配。省略 `dns.final`（空字符串）仍
采用 sing-box 的首个 DNS server 默认值；内置生成策略和规则顺序不变。

<!-- BEGIN GENERATED:core-baseline -->
当前最低支持与资格验证核心为官方 sing-box `1.15.0-beta.1`，
revision `f2f39e661e5cdc0afa08e5b5a35a2b8a0b736798`。版本、revision 与归档摘要统一来自
[核心锁定数据](data/sing-box-core.json)；不代表验证了所有后续版本或定制构建。
<!-- END GENERATED:core-baseline -->

规则语法参见官方
[DNS rule action](https://sing-box.sagernet.org/configuration/dns/rule_action/)、
[DNS rule](https://sing-box.sagernet.org/configuration/dns/rule/) 和
[route default_domain_resolver](https://sing-box.sagernet.org/configuration/route/)。
这些在线文档可能随版本更新；固定 `alpha.8` 源码的协议研究证据与当前
锁定核心检查、本地回环各自的覆盖范围见[协议验证边界](protocol-validation.md)。
当前不生成 `dns_server_address`、`dns_search_domain`、DHCP 或 local
resolver。

[返回 README](../README.md)
