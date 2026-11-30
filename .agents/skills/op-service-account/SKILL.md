---
name: op-service-account
description: >
  1Password CLI for HeroesReplay secrets via the OP_SERVICE_ACCOUNT
  service-account token. Use when cloning onto a new machine, filling
  appsettings.secrets.json, reading op:// URIs, Heroes Profile or Twitch
  credentials, or /op-service-account.
---

# 1Password service account

HeroesReplay development uses a **1Password service account**, not desktop `op signin`. After a git clone on a new PC, run the bootstrap below before `check` or spectate.

## Token

User env **`OP_SERVICE_ACCOUNT`** holds the token (`ops_…`). `OP_SERVICE_ACCOUNT_TOKEN` is not set at User scope, and the official CLI only reads **`OP_SERVICE_ACCOUNT_TOKEN`**. Map it in the process before every `op` call:

```powershell
if (-not $env:OP_SERVICE_ACCOUNT_TOKEN) {
    $t = [Environment]::GetEnvironmentVariable('OP_SERVICE_ACCOUNT', 'User')
    if (-not $t) { $t = $env:OP_SERVICE_ACCOUNT }
    if ($t) { $env:OP_SERVICE_ACCOUNT_TOKEN = $t }
}
```

`SecretResolver` does the same when resolving `op://` values. Never print the token. Never commit it.

This account is **SERVICE_ACCOUNT**. It cannot see vault `Private`. Do not use desktop Allow prompts when this token is set.

## New machine (clone / pull)

1. Install Git, .NET 10 SDK, and 1Password CLI (`winget install --exact Git.Git Microsoft.DotNet.SDK.10 AgileBits.1Password.CLI`). Open a new shell so `op` is on PATH.
2. Clone into **`C:\Projects\HeroesReplay\HeroesReplay`** (the layout in `AGENTS.md`; the bootstrap and `Location` defaults keep runtime state under `C:\heroesreplay`). OBS asset paths in `obs/Default.json` are relative, and heroesreplay rewrites them to the checkout when OBS is closed. `git clone https://github.com/HeroesReplay/HeroesReplay.git C:\Projects\HeroesReplay\HeroesReplay`
3. Set the service-account token **once** at User scope (paste the `ops_` value; do not commit it):

```powershell
[Environment]::SetEnvironmentVariable('OP_SERVICE_ACCOUNT', 'ops_…', 'User')
```

4. New PowerShell, then from the repo root:

```powershell
pwsh -File tools/bootstrap-workstation.ps1
op whoami
dotnet tool restore
dotnet run --project src/HeroesReplay.CLI --no-launch-profile -- check config
dotnet run --project src/HeroesReplay.CLI --no-launch-profile -- check heroesprofile
dotnet run --project src/HeroesReplay.CLI --no-launch-profile -- check twitch
```

`bootstrap-workstation.ps1` creates `C:\heroesreplay\Battle.net`, `Replays`, `Data\Standard`, `Data\Requests`, `Data\Contexts`, `Data\HeroesData`, and `secrets`, copies the OBS collection while OBS is closed and installs the OBS profile template only when the machine has none (an existing `basic.ini` is kept), runs `fill-secrets-from-op.ps1`, then installs the git hooks. Install Battle.net with `winget install Blizzard.BattleNet --location C:\heroesreplay\Battle.net`. Quit HotS and run `heroesreplay client configure` for AhliObs + windowed 1080p. Report only `op whoami` user type and secret **lengths**. Layout: `AGENTS.md` Environments.

## Vault

Name: `Heroes Replay` (id `fk7tudovwzuaa64lvomn6rxwtq`). Quote `op://` URIs that contain spaces.

| Secret | URI |
| --- | --- |
| Heroes Profile v1 Bearer | `op://Heroes Replay/Heroes Profile API Key/password` |
| Twitch access token | `op://Heroes Replay/Twitch SaltySadism/twitchtokengenerator/Access Token` |
| Twitch client id | `op://Heroes Replay/Twitch SaltySadism/twitchtokengenerator/Client Id` |
| Twitch refresh token | `op://Heroes Replay/Twitch SaltySadism/twitchtokengenerator/Refresh Token` |
| Stream key | `op://Heroes Replay/Twitch SaltySadism/stream key` |
| YouTube API key | `op://Heroes Replay/xrstilaqn2jygtuwwde346ozwm/API Key` (item YouTube Uploader) |
| YouTube OAuth client id | `op://Heroes Replay/xrstilaqn2jygtuwwde346ozwm/Client ID` |
| YouTube OAuth client secret | `op://Heroes Replay/xrstilaqn2jygtuwwde346ozwm/Client Secret` |
| YouTube GCP project id | `op://Heroes Replay/xrstilaqn2jygtuwwde346ozwm/Project ID` |

`appsettings.secrets.example.json` also names `op://Heroes Replay/Heroes Profile Twitch Uploader Key/password` for `TwitchExtension:ApiKey` (the Heroes Profile Twitch uploader key from heroesprofile.com/Api/Account, not the v1 Bearer key). `fill-secrets-from-op.ps1` writes it only when a Password item with that exact title is in the vault, and warns otherwise; the other secrets still fill. The item is not in the vault yet (checked 2026-10-08). The Twitch extension stays off (`TwitchExtension:Enabled` false) until `heroesreplay check twitch-extension`, run with `HEROES_REPLAY_TwitchExtension__Enabled=true` for that one process, reports `entitlement.active=True`.

Other items in the vault (`Heroes Profile` and `TikTok` logins, `Salty Sadism - Live` / `PreLive`, the service-account token item) are not read by HeroesReplay. Use the item UUID instead of the name when a title has `(` or would be ambiguous.

To check the table without exposing values, print only whether each URI resolves and its length:

```powershell
$v = op read "op://Heroes Replay/Heroes Profile API Key/password"; "len=$($v.Length)"; $v = $null
```

```powershell
op read "op://Heroes Replay/Heroes Profile API Key/password"
op whoami   # User Type: SERVICE_ACCOUNT
op vault list
```

Twitch Helix Predictions need `channel:manage:predictions` on the access token. EventSub channel-point redemptions need `channel:read:redemptions` or `channel:manage:redemptions`. `check twitch` lists the token scopes and reports what is missing.

## App secrets file

Live values go in gitignored `src/HeroesReplay.CLI/appsettings.secrets.json` (Twitch access token, client id, and refresh token, Heroes Profile v1 Bearer, YouTube API key). `fill-secrets-from-op.ps1` also writes `C:\heroesreplay\Data\client_secrets.json` (Google OAuth desktop client for `youtube uploader` and `youtube library`), copies both files to `C:\heroesreplay\secrets`, and copies the secrets file into every existing CLI `bin` output. The build also copies it to the output directory. Template: `appsettings.secrets.example.json`. Env override prefix `HEROES_REPLAY_`. Do not grep or echo that file for secret values. `check config` prints only `missing`, `set (N chars)`, or `1Password reference (unresolved)`; report the same. The Google account password on the YouTube Uploader item is not used; upload uses OAuth.
