# CLAUDE.md

## 語言

- 所有回應一律用自然、流暢、地道嘅香港繁體廣東話（口語書寫），唔好用書面語、簡體字或者普通話用詞。
- 技術名詞、程式碼、指令、檔名可以保留英文。

## 項目背景

- 呢個係 yande.re / Konachan（Moebooru）嘅 UWP client，由 sw1313 個 fork 接手：https://github.com/sw1313/PRPR
- Remotes：`origin`（自己個 fork：https://github.com/AyaseMitsukasa/PRPR）、`sw1313`（直接上游）、`laplamgor`（原作者，2021 年後冇更新，冇 LICENSE）。本地 branch `master` track `origin/master`。
- yande.re 會對冇 `User-Agent` 嘅 request 回 404。所有 HTTP request 都要經 `YandeClient.CreateHttpClient()` / `ApplyDefaultHeaders()`。
- Build target：Windows SDK 10.0.17763、C++ toolset v142（`Imaging` 係 C++/CX project）。

## Build

- 用 GitHub Actions（`.github/workflows/build.yml`，`windows-2022` runner）build，本機冇裝 VS。只 build x64、SideloadOnly。
- 簽名用 secret `SIGNING_PFX_BASE64` + `SIGNING_PFX_PASSWORD`（張憑證由 `scripts/New-SigningCert.ps1` 整）。CI 會將 manifest 嘅 `Publisher` 改成張憑證嘅 subject，repo 入面嗰份唔好改，方便 merge sw1313 嘅更新。冇 secret 就出 unsigned package，淨係用嚟確認 build 唔 build 到。
- CI 亦會將 Identity Name 改做 `AyaseMitsukasa.MoeCatnip`，同埋換過 PhoneProductId（喺 workflow 嘅 `env` 度設定）。原因：同名但 publisher 唔同嘅 package 唔可以同時裝（0x80073CF3）；同另一個已安裝嘅 PRPR build 共用 PhoneProductId，會令個 app 撳極都開唔到。

## 已知要執嘅嘢

- XAML 有大約 64 句寫死咗嘅簡體中文，要搬去 `PRPR/Strings/*/*.resw`，補齊 en-US 同 zh-Hant。
- `YandeClient` 嘅「內置 hosts」功能（寫死 IP + 無視憑證 InvalidName）要刪走或者重寫。
- `Posts.cs` 自製嘅 `AsyncInfo` 頂替咗系統版本，會無視 cancellation。
- `TagSyncService` 嘅 mirror 清單有已經死咗嘅 `cdn.staticaly.com`。
