# YouTube WS actions

The optional settings use the action sequences from [Flowseal service.bat](https://github.com/Flowseal/zapret-discord-youtube/blob/25e5ea9d7ac0938bbfbce8e13537cb15f14d227e/service.bat), distributed under MIT. Attribution is recorded in the [source manifest](tz-source-manifest.json). The [MIT license](third-party/flowseal-LICENSE.txt) is included.

The default `disabled` preserves the preset. The three other modes add a googlevideo TLS filter before an explicitly scoped YouTube TLS block. Presets without such a block remain unchanged. The fake mode uses a zero blob. Discord and game blocks are retained. The engine checks the pinned Lua files and required functions before launch, including candidate probes.

The pinned runtime lacks Flowseal's `wssize_first_retry` and `wssize_fixer`. These modes therefore use the compatible action sequences without the upstream retry/fixer behavior. The existing TCP window setting remains separate. A selected mode is included in the probe verification key and is applied on the next engine start. Automatic comparison of all WS modes and per-network mode selection remain outstanding.

Actual video stability and IPv4/IPv6 CDN behavior require live validation on the user's network.
