# Окружение и совместимость

Дополнение 0.4.0: native reference `Beat Saber_Data/Managed/PlatformUserModel.dll`, assembly 0.0.0.0, SHA256 `07E513E1C4428E865E599686FA9EDB6CB29F5410EF77B7911585FD4AD3B9864F`. Новых NuGet/plugin dependencies нет. Mono.Cecil проверены `IPlatformUserModel.GetUserInfo(CancellationToken): Task<UserInfo>`, событие `platformUserInfoDidChangeEvent: Action<UserInfo>`, поля UserInfo `platform/platformUserId/userName` и enum Platform.Steam. Steam async implementation после platform initialization получает SteamUser.GetSteamID() и UInt64.ToString(); auth token API не вызывается. Исходные IL/metadata, включая Zenject InjectOptional, проверены на фактических DLL 1.40.8. Доступность optional binding из menu scope и получение текущего Steam ID ещё требуют запуска 0.4.0 в игре.

Проверка: 2026-12-04. В исходном каталоге был только `BoardX_SPEC.md`, Git metadata отсутствовала. Спецификация оставлена без изменений. SDK 10.0.103, MSBuild 18.0.11; мод и Core — netstandard2.1, тесты — net10.0. Глобальные инструменты не устанавливались.

Источник reference assemblies — локальная установка **1.40.8**. Версия дополнительно подтверждена существующим BSIPA логом: `Game version set early to 1.40.8_7379`. Абсолютный путь задаётся через `BOARDX_GAME_ROOT`/MSBuild `GameRoot`, в репозиторий не записывается. Каталогов Shared/ILSpy и Shared/LibSource для этой версии не оказалось; сигнатуры и нужные IL-инструкции проверялись Mono.Cecil из установленной игры, без загрузки исполняемого кода рейтинговых модов и без копирования реализации.

## Зафиксированные DLL

| Путь относительно GameRoot | Версия manifest / assembly | SHA256 |
|---|---|---|
| Plugins/LeaderboardCore.dll | 1.7.0 / 1.7.0.0 | C469FD12BA0376BFA84C02C73FE7D72A6A8D61EEF364EFE91B31FA24171B9C4C |
| Plugins/BSML.dll | 1.12.5+bs.1.40.0 / 1.12.5.0 | 77E8E4466ED33C9DCAACBA628415A9A96A3534780FCDC2632C018C7A0385ADA0 |
| Plugins/SiraUtil.dll | 3.2.1+bs.1.40.0 / 3.2.1.0 | B4C0242EFC5E7DA7C7B18D9FC09298B2B8A0D099393A55E9D235A93A7F0ED02B |
| Beat Saber_Data/Managed/IPA.Loader.dll | 4.3.6 / 2.0.0.0 | 3315F09A33B97DB776206299D37002E50FC64EA84825640CE63EEEF177C5A0AC |
| Beat Saber_Data/Managed/Newtonsoft.Json.dll | file 13.0.2 / 13.0.0.0 | A56146202232958F46BD6A28B5A7DA166AEA123EE0D646735A46E5C341DFBF1F |
| Beat Saber_Data/Managed/UnityEngine.CoreModule.dll | 0.0.0.0 | 921DA3F83AD5617975F7982D8E96A32F8F9613F5E952CE1578368FF554A31ECF |
| Beat Saber_Data/Managed/Zenject.dll | 0.0.0.0 | 2031FF13D801ACCF409E3F4D02ADB9C61AA7A07DA8E23A8A7F996716D0E82E49 |
| Beat Saber_Data/Managed/DataModels.dll | 0.0.0.0 | B95112A1A581F52070195B419600591C98ADFB5E225DCB49C819F69B61C703B8 |

Повторить чтение metadata и хешей:

```powershell
./tools/Inspect-Dependencies.ps1 -GameRoot $env:BOARDX_GAME_ROOT | ConvertTo-Json -Depth 5
```

В Libs также есть Newtonsoft.Json с тем же assembly version; существующий лог указывает на разрешение Managed-копии. Core использует NuGet 13.0.2, совпадающий с file version Managed. Newtonsoft не включается в установочный набор. Игровые ссылки `Private=false`, `ExternallyResolved=true`: сборка не распространяет DLL игры и не пытается разрешать весь граф игровых зависимостей средствами .NET SDK.

## Подтверждённый API LeaderboardCore 1.7.0

```text
CustomLeaderboardManager.Register(CustomLeaderboard)
CustomLeaderboardManager.Unregister(CustomLeaderboard)
CustomLeaderboard.panelViewController : HMUI.ViewController (protected abstract)
CustomLeaderboard.leaderboardViewController : HMUI.ViewController (protected abstract)
CustomLeaderboard.leaderboardId : string (protected virtual)
CustomLeaderboard.ShowForLevel(BeatmapKey?) : bool
INotifyLeaderboardSet.OnLeaderboardSet(BeatmapKey)
```

`BeatmapKey` находится в DataModels; поля `levelId`, `difficulty`, `beatmapCharacteristic`. Уведомление о карте рассылается всем `INotifyLeaderboardSet`; BoardX хранит только собственную копию контекста и запускает HTTP лишь при активном UI. Регистрация использует assembly name вызывающего плагина; BoardX оставляет `leaderboardId` пустым и регистрирует один рейтинг. Initialize/Register и Dispose/Unregister симметричны в menu scope.

В IL `LeaderboardCore.Plugin.OnEnable` ScoreSaber ищется как активный **или disabled** plugin, после чего при наличии metadata применяются SS Harmony patches. Отсутствие ScoreSaber обрабатывается отдельной веткой; BL/AS для этого API не нужны. Это статическое свидетельство, а не игровой тест без рейтинговых модов.

Сравнивались [исходники LC commit 196278f](https://github.com/rithik-b/LeaderboardCore/tree/196278fac67fe2f98aeadaa3d5aee9561fecd8aa); идентичность всех исходников установленной DLL этому commit не доказана. Для реализации использованы фактические сигнатуры DLL, не предположение о совместимости master.

## Подтверждённое ограничение локальной установки

Manifest LeaderboardCore указывает `gameVersion: 1.37.4`, BSML/SiraUtil — 1.40.0. В существующем `Logs/_latest.log` (до установки BoardX) при ScoreSaber 3.4.2 зарегистрировано:

```text
[ERROR ... | LeaderboardCore] Error applying Harmony patches:
Patching exception in method ... PanelView_SetIsLoaded::TargetMethod()
... NullReferenceException ... IL offset 0x19
```

Причина подтверждена IL и metadata: LC вызывает `scoreSaber.Assembly.GetType("ScoreSaber.UI.Leaderboard.PanelView").GetMethod("set_isLoaded", ...)`; в установленном ScoreSaber тип `ScoreSaber.UI.Leaderboard.PanelView` отсутствует. Наличие SS DLL и успешная компиляция BoardX не устраняют этот дефект. Даже простое отключение SS может не убрать ветку LC, так как он проверяет disabled metadata.

BoardX не исправляет и не заменяет сторонние DLL. После установки BoardX 0.1.0 пользователь подтвердил: рейтинг отображается, результаты загружаются. Поэтому ошибка конкретного SS-патча **не является доказанным блокером просмотра BoardX**; прежняя оценка необходимости замены LC до просмотра была слишком строгой. Ошибка сторонней интеграции остаётся подтверждённой, но не требует обходного UI или патчей BoardX. Полная матрица модов, отправка результатов и длительные переходы ещё не проверены. В 0.2.0 используются те же LC API и DLL; новые переключатели/пагинация требуют отдельной игровой проверки.

## Мультиверсионная сборка

Цель сборки мода задаётся обязательным параметром `-p:GameVersion=1.40.8` или `-p:GameVersion=1.44.1`. `GameRoot` используется как источник зависимостей, а выбор соответствующей установки остаётся за вызывающей стороной. BoardX.Core собирается и тестируется отдельно без игровых параметров.

| Beat Saber | BSIPA | BSML | SiraUtil | LeaderboardCore | Платформенная DLL |
|---|---|---|---|---|---|
| 1.40.8 | 4.3.6 | 1.12.5 | 3.2.1 | 1.7.0 | PlatformUserModel.dll |
| 1.44.1 | 4.3.7 | 1.14.1 | 3.3.1 | 1.7.0 | OculusStudios.Platform.Core.dll |

Версии BSIPA подтверждены игровыми логами, остальные версии сверены с метаданными установленных DLL. В 1.40.8 адаптер локального игрока использует `IPlatformUserModel.GetUserInfo` и событие изменения профиля. В 1.44.1 прежний интерфейс отсутствует в PlatformUserModel.dll. Адаптер читает `IPlatform.vendor` и `IPlatform.user.userId` при запросе локального игрока. В проверенном интерфейсе новой версии нет эквивалентного события изменения профиля. Доступность привязки Steam в меню 1.44.1 и поведение при изменении профиля требуют проверки в игре.

Чтобы добавить новую цель, проверьте DLL игры и версии модов. Добавьте профиль `GameVersion` в BoardX.csproj с зависимостями манифеста и специализированными ссылками. Обновите набор поддерживаемых целей в проверке параметра, настройках каталогов и скрипте упаковки. Символ компиляции и адаптер нужны только при различии используемого API. Соберите новую цель и повторно соберите существующие цели. Проверьте встроенный манифест, ссылки, содержимое ZIP и работу в игре. Код BoardX.Core и шаблон манифеста общие.
