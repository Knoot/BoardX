# Идентификаторы игроков: обязательный контекст проекта

Постоянный Player Profile использует точный локальный Steam ID из общего LocalPlayerSource и проверяет его в каждом профильном ответе. Мигрированные ID BL и объединённые ID AS требуют явной поддержки account linking. [Семантика Player Profile](player-profile.md).

Основное требование — раздел 6 [BoardX_SPEC.md](../BoardX_SPEC.md). Этот документ нельзя удалять при рефакторинге идентификации. Exact match — осознанное ограничение MVP, а не гарантия одинаковых профильных ID у одного человека во всех сервисах.

## Подтверждённые источники

Проверка исходников 2026-12-04:

- [BL HttpContextExtensions, commit 1474312](https://github.com/BeatLeader/beatleader-server/blob/1474312940511b2810f403649cae80a15684baac/Extensions/HttpContextExtensions.cs): поиск account links по OculusID/PCOculusID и возврат SteamID, если заполнен, иначе PCOculusID. Профильный ID может отличаться от исходного платформенного. Числовые диапазоны сервера не являются универсальной схемой платформ.
- [ScoreSaber API docs](https://scoresaber.com/api/docs/): текущая схема содержит Oculus email merge challenge/verify/confirm и `mergedPublicPlayerIds` в результате merge. Это не доказательство публичного анонимного доступа к полной карте связей. Исследованный [PC client commit 875564d](https://github.com/ScoreSaber/pc-mod/tree/875564d27c0989030c5202267ccf0ea9addcd87a) не считается исходниками установленной версии 3.4.2.
- [AS Reloaded OauthService, commit b098761](https://github.com/accsaber/accsaber-reloaded-backend/blob/b0987612d31364c663adb64dc7bf876b0039e3bb/src/main/java/com/accsaber/backend/service/oauth/OauthService.java): `requireLoginUser` вызывает `duplicateUserService.resolvePrimaryUserId(providerUserId)` перед поиском active user. BL/Steam login не гарантирует сохранения исходного ID. Это Reloaded, не старый AccSaber API.

## Реализация среза

`PlayerIdentity` хранит provider, строковый ProfileId, необязательные Platform и PlatformId. BL REST предоставляет `playerId`, вложенный `player.id` и `player.platform`; платформенный origin ID отдельно из этих полей не выдумывается. Парсер проверяет согласованность двух профильных ID. SS v2 предоставляет вложенный `player.id`, но не платформу: SS Platform/PlatformId остаются unknown; Steam/Oculus не выводятся из длины или диапазона ID. `player.name` используется для отображения, `playerNameInGame` с rich text не используется.

Идентификаторы JSON string и integer читаются как точные строки. Нет промежуточного `double`, float, JavaScript Number, удаления нулей/префиксов или эвристик Steam/Oculus. JSON floating point в ID отклоняется. Отсутствующий ID — ошибка контракта строки BL, а не совпадение с пустой строкой.

`PlayerIdentityResolver.Match` возвращает статус и причину: ExactMatch при `StringComparer.Ordinal`, NotMatched при разных ID, Unknown при отсутствующем ID, Ambiguous при известных противоречащих платформах. Разрешение aliases/account links не реализовано. Имена, аватары, score и округлённая accuracy не участвуют в сопоставлении. Отсутствие match не доказывает отсутствие аккаунта или результата.

Например, два ID `76561198000000001` и `76561198000000002` остаются разными даже при известных внешних account links; это синтетический пример ограничения, не утверждение о конкретных реальных аккаунтах. Совпадающий текст ID при известных разных платформах не сливается. Смена display name при неизменном ID не меняет результат.

Provenance: ScoreRow хранит raw ScoreId, PlayerIdentity, rank, modifiedScore, accuracy (0–1), nullable actual PP, timeset и modifiers; LeaderboardPage.Query хранит provider, map/difficulty/mode, context/scope/page/page size/player selection. BL context=general, SS context=active-realm; scope=global, page size=10, PlayerId=null. RetrievedAt — время получения; LeaderboardState.FromCache отличает кеш от REST. SS createdAt сохраняется как исходная ISO-строка, BL timeset — как исходная строка, их форматы не считаются идентичными. В 0.3.0 secondary provenance хранится отдельно, как описано ниже. Integration snapshots не реализованы.

**Совпадение аккаунта не означает совпадение прохождения.** Разные ScoreId/сервисы остаются отдельными записями. С 0.14.0 соответствие оценивается отдельным [Play Match Resolver](play-matching.md) после точной проверки аккаунта. Нельзя выводить совпадение из одинаковой accuracy или времени.

### Вторичные результаты 0.3.0

SecondaryQuery хранит исходный ID первичной строки, provider, map, context и scope=player-best. SecondaryScore отдельно хранит фактически возвращённый PlayerIdentity, raw score ID, metrics/actual Points (PP либо AP), timestamp/modifiers, RetrievedAt и исходные AS blScoreId/ssScoreId. SecondaryCell хранит результат identity match с причиной, статус и причину сопоставления прохождения, состояние и FromCache. Первичный ScoreRow никогда не заменяется вторичным.

AS REST userId читается как точная строка, UUID результата валидируется без переписывания. Платформа остаётся unknown. Проверка Long-совместимости параметра userId — только ограничение Java endpoint, не способ определения платформы. ScoreQueryService.resolvePrimaryUserId применяется и при personal GET. При несовпадении канонического userId с исходным ID ячейка IdentityMismatch не показывает AP как совпавший результат; исходный secondary score сохраняется для диагностики. То же правило действует для BL/SS и конфликта известных платформ.

AS возвращает blScoreId/ssScoreId. Исследованный ScoreService.findRecentMatchingPlay может достраивать связи по scoreNoMods и временному окну, поэтому ссылки сохранены, но не считаются гарантией физически одного прохождения. С 0.14.0 маркер `*` обозначает Unknown, Different или Conflict при фактическом значении PP/AP. Подробности — [ui-regressions.md](ui-regressions.md). В 0.3.1 короткая приватная подсказка показывает provider/cache/status и объяснение маркера; raw IDs/context/secondary accuracy остаются в DTO, а не помещаются в общий tooltip.

SS Unranked — отдельное состояние, не NotFound, Error или фактический нулевой PP. Ranked metadata не меняет identity match; настоящие нули на RANKED сохраняются, PP неприменимого/неизвестного рейтингового контекста не показывается как число.

NotFound после personal 404 не доказывает отсутствие аккаунта; UnknownMetric означает возвращённый score без points; Error, Unsupported и IdentityMismatch отдельны. Имена и значения primary score в сопоставлении не участвуют. Два разных связанных ID намеренно не сливаются.

### Локальный игрок и личная строка 0.4.0

Для Steam используется игровая `IPlatformUserModel.GetUserInfo(CancellationToken)` и `UserInfo.platformUserId`, без рейтинговых модов. Сигнатуры и IL проверены в PlatformUserModel.dll из 1.40.8: Steam-реализация получает `SteamUser.GetSteamID()` и преобразует его UInt64 в строку. Получение UserInfo не вызывает API auth token. `userName` не используется; ID сохраняется без преобразований как ProfileId/PlatformId с Platform=steam. Это проверка DLL, не подтверждение доступности DI binding/получения текущего аккаунта в игровом запуске 0.4.0.

Для SS auth 0.27.0 на 1.40.8 game ID дополнительно сверяется с текущим Steam ID при активном Steam login. Имя для допустимого обмена берётся из Steam persona API. Событие `platformUserInfoDidChangeEvent` прежней активации меню отбрасывается. Сессия подтверждает identity только через проверенный ответ viewer. [Контракт SS auth](ss-authentication.md).

Остальные платформы, отсутствующая optional binding, пустой ID и ID=0 дают NoIdentity без personal REST. Нет чтения токенов, конфигураций BL/SS или статического кеша аккаунта. Запрос Global по-прежнему передаёт пустой `player`.

PersonalScoreLoader сначала ищет exact ID без конфликта платформ на текущей странице. При совпадении повторно использует исходные rank/score/accuracy/PP/ScoreId/RetrievedAt без HTTP; иначе выполняет один personal GET первичного сервиса. Возвращённый профиль с другим ID или конфликтующей платформой даёт IdentityMismatch без присвоения результата игроку и без кеширования. 404, сбой и неизвестная идентичность различаются. Linked account mappings не угадываются; NotFound не означает отсутствие результата у того же человека под другим ID.

SecondaryScore сохраняет nullable исходный Rank; он не вычисляется по странице или score. На SS unranked/unknown личные score/accuracy/rank доступны, PP=null. Для BL personal payload не содержит withPp: если все результаты непустой primary page имеют PP=null, личный PP также скрывается как консервативное ограничение контекста; это не определение ranked status по нулевым значениям. При пустой BL page этой проверки нет, используются исходные nullable personal PP. Дальнейшая проверка BL applicability остаётся в бэклоге.

Личная строка находится внутри прежнего viewport. С 0.5.0 secondary PP/AP повторно используются при наличии того же ID и ScoreId на отображаемой странице. Для внестраничного личного результата после проверки primary identity выполняется не более двух дополнительных lookup (другой BL/SS и AS), через тот же SecondaryEnricher/кеш 256 entries/TTL 2 минуты. PersonalScoreSnapshot сохраняет отдельный SecondaryRow; primary score/rank/accuracy и исходная Global page не заменяются. Secondary получает raw ID фактически подтверждённого личного primary score, а не имя или предположительный linked ID. IdentityMismatch, NotFound, Unranked и Error используют прежние правила. Совпадение аккаунта по-прежнему не доказывает совпадение прохождения: для личной строки действуют те же правила Play Match Resolver.

Кеш personal ограничен 32 query, TTL 2 минуты, включает provider/map/context/raw ID; отрицательные ответы и ошибки не кешируются. Смена `platformUserInfoDidChangeEvent` инвалидирует personal cache и поколение загрузки, Hide отменяет запросы; поздний ответ не публикуется и не кешируется. Подписка menu-scoped и симметрично снимается; чтение UserInfo ограничено 10 секундами даже при игнорировании отмены платформенной реализацией.

## Проверки и дальнейшая работа

Fixtures обезличены; тестируются большой Steam64 в JSON integer, одинаковый ник с разными ID, exact ID независимо от имени, разные связанные ID, неизвестный ID, конфликт платформ и разные score одного аккаунта. Debug-диагностика ошибок включает provider/map context и тип ошибки, но не массовые player ID; обычный Info-лог результатов отсутствует.

Бэклог: публичные aliases/mappings и направление канонизации каждого сервиса, подтверждённая совместимость пространств ID, игровой тест Steam local ID и проверка других платформ, кеш mappings с инвалидацией, неоднозначность и отдельное сопоставление конкретных прохождений. Не добавлять канонизацию по догадкам.

