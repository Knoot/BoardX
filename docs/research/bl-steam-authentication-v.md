# BeatLeader Steam Authentication Research V

Исходная ревизия BoardX `d180b6592b809d2ea46ff85f4c09bee7d2fba25a`, версия 0.21.4. Steam PCMod, Windows.

**Platform Consumer — Insufficient Evidence** на обеих версиях. BoardX уже может разрешить тот же игровой API через menu DI. На 1.44.1 реализация явно предусматривает совместное ожидание внутренней операции. Допуск дополнительного caller для нужного сценария пока не подтверждён. **Independent BL Session — Blocked.** Требуется контракт независимой read-only сессии, назначения proof и проверки identity.

## Четыре цепочки по IL установленных DLL

| Клиент | Вход, identity и proof |
| --- | --- |
| BL / 1.40.8 | `BeatLeader.Installers.OnMenuInstaller.InstallBindings` → `BeatLeader.APIV2.Authentication.Login` → `PlatformTicket` → `PlatformTicketInternal`. Identity читается через `BS_Utils.Gameplay.GetUserInfo.GetUserAsync` и игровой `IPlatformUserModel.GetUserInfo`. Модель находится через `PlatformLeaderboardsModel`. Ветка Steam вызывает игровой `PlatformAuthenticationTokenProvider.GetAuthenticationToken` → `IPlatformUserModel.GetUserAuthToken`. `BeatLeader.APIV2.AuthRequest.Send` выполняет BL exchange. |
| SS / 1.40.8 | `LeaderboardBeatmapController.OnLeaderboardSet`, `LeaderboardScreenLoader.Load` или `LudusSessionService.OpenSessionConnection` → `GameSessionService.EnsureAuthenticated` → `SignIn` → `CreatePlatformPlayerInfo`. `Legato.Platform.GamePlatformAdapter` из ScoreSaber.dll получает через DI `IPlatformUserModel`. Identity — `GetUserInfo`, proof — `GetAuthToken` → игровой `GetUserAuthToken`. Далее `AuthenticateWithScoreSaber` → `IScoreSaberApiClient.AuthenticateGame`. |
| BL / 1.44.1 | Тот же menu installer вызывает `BeatLeader.API.Authentication.Login` → `PlatformTicket` → `PlatformTicketInternal`. Начальное чтение через BS_Utils, на платформенной ветке identity строится из `IPlatform.key`, `user.userId` и `user.displayName`. Созданная BL обёртка `PlatformAuthenticationTokenProvider` использует найденный `IPlatform`. Ветка Steam → `GetAuthenticationToken` → `IPlatform.user.GetAccessTokenAsync` → `BeatLeader.API.AuthRequest.Send`. |
| SS / 1.44.1 | Те же точки запуска и `GameSessionService`. Menu DI внедряет `IPlatform` в `Legato.Platform.GamePlatformAdapter`. Identity — `IPlatform.user.userId`, `GetAuthToken` напрямую возвращает Task от `IPlatform.user.GetAccessTokenAsync`. Далее `AuthenticateWithScoreSaber` → `AuthenticateGame`. |

В обеих версиях проверены значение enum `Steam = 1` и соответствующие ветви BL. `GetXPlatformAccessToken` находится в соседней ветке. На 1.40.8 старый namespace `BeatLeader.API` также содержит auth-код, menu installer запускает `APIV2`. SS имеет собственные проверки сессии и отменяемую задержку в `SignIn`. BL содержит `ResetLogin` при смене сервера и в обработке ошибок запросов. Эти места вызова не устанавливают фактический граф обновления, повторного входа и отмены при Soft Restart.

### Точки IL и владение

| Игра | Метод | Наблюдение |
| --- | --- | --- |
| 1.40.8 | `PlatformAuthenticationTokenProvider/<GetAuthenticationToken>d__16.MoveNext`, IL_0017 | `IPlatformUserModel.GetUserAuthToken()` |
| 1.40.8 | `Legato.Platform.GamePlatformAdapter/<GetAuthToken>d__3.MoveNext` | Тот же интерфейс, `Task<PlatformUserAuthTokenData>` |
| 1.44.1 | `PlatformAuthenticationTokenProvider/<GetAuthenticationToken>d__12.MoveNext`, IL_001c | `IPlatformUser.GetAccessTokenAsync()` |
| 1.44.1 | `Legato.Platform.GamePlatformAdapter.GetAuthToken`, IL_000b | Тот же интерфейс, `Task<string>` |
| 1.44.1 | `PlatformUser/<GetAccessTokenAsync>d__19.MoveNext`, IL_0019–IL_00b4 | Чтение cache, ожидание незавершённой внутренней Task либо запуск новой |

**1.40.8.** `GameInit.PlatformInstaller.BindPlatformUserModel` связывает `SteamManager`, `SteamInit` и `SteamPlatformUserModel` по `AsSingle`. `GetUserAuthToken` проверяет готовность, создаёт временный callback и ждёт до 10 секунд. Общей сериализации на этой границе и correlation по handle нет. Завершённый callback снимается, поэтому новый последовательный вызов не завершит ожидание уже ушедшего caller. Поздний ответ и пересечение со следующим refresh остаются возможными. Игра отбрасывает handle. Стоимость удержания ресурсов не измерялась, а caller не получает handle и не обязан отменять его.

**1.44.1.** `GameInit.PlatformInstaller.InstallBindings` использует существующий `IPlatform` через `FromInstance(...).AsSingle()`. Кеш и внутренняя Task находятся в `OculusStudios.Platform.Steam.PlatformUser`. При cache miss этот объект выпускает Steam proof с audience `oculus-xplat-backend`, ждёт до 20 секунд и владеет handle. `TryInvalidateAuthSession` и `Dispose` управляют этим ресурсом. По IL клиентам доступна общая операция на одном экземпляре provider. Равенство внешних Task не обязательно из-за async-обёртки BL. Общий экземпляр и ветка cache hit в конкретном запуске отдельно не измерены. Caller может прекратить собственное ожидание без обращения к game-owned disposal. Жизнь provider через Soft Restart в игре не измерялась.

Дополнительные SHA-256. GameInit.dll 1.40.8 — `544B88B56B84D7B20C62417A72AAF22BFE926ABE65279904E3107CCDF479BAC2`. GameInit.dll 1.44.1 — `FA43D6A0B4B4A7A80963BB22CFD910D2D3A6417A5E7E3293FE0BB5577D7575D9`. PlatformUserModel.dll 1.44.1 — `8B3A9731789D5D5C7DF068471E918908D546982569E836CC67241FC29D1AF364`. Хеши игровых Steam providers и BL 0.10.666 / SS 3.4.2 совпали с Research IV. Закреплённые исходники BL и SS перечислены в Research I. [Research IV](bl-steam-authentication-iv.md) · [Research I](independent-steam-authentication.md#16-источники-с-закреплёнными-commit-sha).

## Gate A и Gate B

| Уровень | Решение | Недостающее подтверждение |
| --- | --- | --- |
| A / 1.40.8 | Insufficient Evidence. Сигнатура доступна, штатное сосуществование двух клиентов наблюдалось. Установленного отказа третьего caller нет. | Допустимость дополнительного вызова и гарантии против перекрытия со штатным refresh. Пассивная трасса может описать конкретный запуск, контракт требуется уточнить у владельцев платформенного кода. |
| A / 1.44.1 | Insufficient Evidence для live третьего caller. Внутреннее разделение операции подтверждено статически. | Допуск дополнительного caller и проверяемое состояние перед вызовом. Готовые HTTP-сессии BL/SS не гарантируют cache hit. Пассивная корреляция экземпляра provider и состояний операций могла бы сузить этот пробел. |
| B / обе | Blocked. Steam-ветка оригинального BL использует результат штатного provider, но это не устанавливает разрешённость отдельной сессии мода. | Подтверждение от BL, что тот же proof подходит независимому клиенту, включая audience 1.44.1, и документированные правила exchange, проверки identity, refresh и параллельных сессий. |

BoardX уже получает эти игровые сервисы в menu DI через LocalPlayerSource. Независимость от BL/SS для получения сервиса подтверждена статически. Runtime без оригинальных модов не проверялся. Valve связывает audience с проверяющей стороной. Наблюдение штатного BL login не заменяет подтверждение допуска другого клиента. [Steamworks ISteamUser](https://partner.steamgames.com/doc/api/ISteamUser#GetAuthTicketForWebApi) · [Steamworks AuthenticateUserTicket](https://partner.steamgames.com/doc/webapi/ISteamUserAuth#AuthenticateUserTicket).

## Пассивные запуски и очистка

| Версия | Меню и выход | Последовательность штатных сообщений |
| --- | --- | --- |
| 1.44.1 | PID 46328, MainMenu, completed, exit 0 | 04:18:26 SS setup → 04:18:27 Ludus ready → 04:18:31 BL login |
| 1.40.8 | PID 20948, MainMenu, completed, exit 0 | 04:19:07 SS setup → 04:19:08 Ludus ready → 04:19:13 BL login |

Два обычных холодных запуска через BSTestRunner `9e7bc918bf6b07b0f270baf2e0d982c270d1f9bf`, сначала 1.44.1. Штатные журналы подтверждают готовность клиентов в этих сеансах. Они не раскрывают порядок начала provider calls, перекрытие, фактический счётчик ticket requests или тождество внутренней Task. Специальный probe в этой итерации не устанавливался. Сосуществование с третьим caller, подписочные запросы, Soft Restart и runtime без BL/SS остаются Not Tested.

Исследовательский бюджет: 0 дополнительных proof calls, 0 login attempts, 0 HTTP GET. Публичные Skill Triangle данные переиспользованы из Research IV. В полном офлайн-наборе BoardX прошли 578 тестов. Исполняемый код и BSTestRunner не изменялись, новых синтетических тестов нет. Оба процесса завершены. Pending пуст, run-once requests и исследовательские DLL отсутствуют. BoardX 0.21.4.0 и оригинальные BL/SS проверены по DLL и хешам. Локальные сырые логи остались вне Git.

## Следующая итерация после появления подтверждений

Минимальный consumer разрешает игровой сервис в меню, объединяет только собственные запросы BoardX и отменяет своё ожидание независимо от игрового provider. После допуска BL создаёт отдельную read-only HTTP-сессию с проверкой identity и границей session generation. Смена Primary, Normal/Shadow и Handoff используют действующую сессию. Смена identity, выход из меню или disposal очищают локальное состояние. При Soft Restart сервис разрешается заново. При ошибке HTTP или истечении сессии применяется анонимный режим до разрешённого обновления.

> Is a third-party Beat Saber mod allowed to establish its own read-only BeatLeader session using the Steam proof returned by the same game-owned provider as the original BL mod, including oculus-xplat-backend on 1.44.1? If so, please confirm the exchange, the read-only verification of session identity, and whether the additional session can coexist with the original clients without invalidating them.
