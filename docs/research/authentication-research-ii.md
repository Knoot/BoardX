# BoardX — Authentication Research II

Дата: 15 декабря 2026. Production: 0.20.1, база `aa7d8e5a276b012d4d404e4194ee66b03f457c94`. Только Steam, игры 1.40.8 / 1.44.1.

## 1. Executive summary

**SS Friends: Insufficient Evidence для общей замены; совпадение подтверждено в узких игровых сценариях обеих версий.** Восемь контекстов: 1.44.1 — 4/2/1/2 строки, 1.40.8 — 3/1/2/1. Полностью совпали Player/Score IDs, порядок, modifiedScore, rank и You. Realm 1, Hide NA Off, стабильные 9 друзей; всего 8 anonymous GET, без новой авторизации. Многопагинные наборы, пустая таблица, отсутствие You и ties не проверены. [GAME-1441, GAME-1408]

**Безопасного готового Steam authentication contract пока нет ни для общей реализации, ни отдельно для 1.40.8.** Целевой индекс прямых вызовов не обнаружил альтернативного штатного web-ticket пути с корректным ownership в 1.40.8. Для 1.44.1 публичный game-owned proof имеет фиксированное назначение и общий callback, а согласованное многосервисное использование не подтверждено. Не предлагается выпускать raw ticket, патчить игру или читать поля credentials. [IL-II, R1; подтверждено IL / не установлено для разрешённого использования]

**Новые подтверждения:** исходники SS 3.4.2 показывают, что стрелка page-down не подтверждает наличие следующей страницы; исходный v2 total теряется при преобразовании snapshot в отображаемую модель. Публичная выборка 12 результатов подтвердила частичный mapping legacy/v2. OAuth SS существует, но официальный анонс требует одобрения приложений; опубликованного Friends scope не найдено. [SRC-SS, API-II, DOC-SS]

Самостоятельная авторизация **не является доказанно необходимой** для SS Friends. Но и достаточность anonymous filter ещё не доказана. Решение зависит от игрового сравнения, realm/Hide NA/server Friends contract и полноценного mapping. Для BL следующий этап — получить ответы на proof/session gates, затем один согласованный read-only эксперимент собственных cookies и metadata. [рекомендация]

## 2. Выполненные эксперименты

Статусы ниже относятся к конкретной проверке, а не к разрешению всей будущей архитектуры. Игровые проверки отделены от статических и синтетических.

| Проверка | Результат | Доказательство / граница вывода |
|---|---|---|
| Повторное использование Research I | Passed | Прочитаны отчёт, fingerprints, IL, API aggregates и контракты; базовые smoke friends tests не повторялись |
| Дополнительный поиск штатных Steam auth callers | Passed | Индекс прямых managed calls; отсутствие подходящей альтернативы в исследованном scope, не доказательство невозможности любого API |
| Безопасный Steam contract | Blocked | Ownership 1.40.8, назначение proof 1.44.1, callbacks и отсутствие серверного подтверждения |
| Synthetic callback interference | Passed | Собственный фильтрующий listener не защищает чужой listener без handle-check; не игровой тест |
| Преобразование страниц / сравнение / неполные наборы | Passed | 20 015 assertions, включая visual pages до 10 000, границы 12→10, global rank, missing pages |
| Новое публичное сравнение mapping legacy/v2 | Passed | 3 GET, 12 совпавших score identities; только агрегаты, без сохранения ID |
| Общая формула Accuracy | Insufficient Evidence | В немодифицированной выборке ratio совпал; другие scoring versions/modifiers не доказаны |
| Сборка временного модуля 1.40.8 | Passed | 0 errors, 1 MSB3277 warning; menu/UI/provider/anonymous HTTP проверены в игре, не все lifecycle сценарии |
| Сборка временного модуля 1.44.1 | Passed | 0 errors, 2 MSB3277 warnings; menu/UI/provider/anonymous HTTP проверены в игре, не все lifecycle сценарии |
| Аудит compiled module | Passed | Нет вызовов ticket/auth/upload/Steam lifecycle; manifest соответствует игре; один postfix публикации SS |
| Установка 1.44.1 | Passed | Одна новая DLL через IPA/Pending; BoardX/BL/SS hashes не изменились; игра автоматически не запускалась |
| Установка 1.40.8 | Passed | Одна новая DLL через IPA/Pending; BoardX/BL/SS hashes не изменились; игра автоматически не запускалась |
| SS-RES-01: platform/provider в игре 1.44.1 | Passed | 9/9 unique, zero/empty 0, provider = Immediate/Immediate; стабильность до/после REST |
| SS-RES-02/03: четыре Friends контекста 1.44.1 | Passed для наблюдений | Полный small-set порядок/identity/score/rank/You совпал; общий equivalence verdict остаётся Insufficient Evidence |
| SS-RES-01: platform/provider в игре 1.40.8 | Passed | 9/9 unique, zero/empty 0, provider = Immediate/Immediate; стабильность до/после REST |
| SS-RES-02/03: четыре Friends контекста 1.40.8 | Passed для наблюдений | Полный small-set порядок/identity/score/rank/You совпал; общий equivalence verdict остаётся Insufficient Evidence |
| BL собственная сессия / подписочные stars | Blocked | В этой итерации запрещены до proof/session gates и отдельного согласования |

Артефакты: [build-audit.json](authentication-ii/build-audit.json), [offline-results.json](authentication-ii/offline-results.json), [mapping-sample.json](authentication-ii/mapping-sample.json), [install-1.44.1.json](authentication-ii/install-1.44.1.json), [install-1.40.8.json](authentication-ii/install-1.40.8.json).

## 3. Действия пользователя

**Все необходимые ручные действия вынесены в [единый план сеанса](authentication-ii/game-session-plan.md).** Для каждой версии: запуск вручную, явный Start, открытие оригинального SS Friends и последовательных страниц на уже существующих картах, Compare, Stop. Новые прохождения, PP, отправка результатов, изменения аккаунта/настроек и ожидание между прохождениями не требуются.

Пользователь вручную провёл сеанс сначала на 1.44.1, затем на 1.40.8: самостоятельно открыл оригинальный Friends и выполнил Compare. В обоих сеансах получен стабильный финальный aggregate. DLL обеих версий добавлены через IPA/Pending, отдельно от production. Карты без You, пустая выборка, несколько страниц и одинаковые score в принятых контекстах не встретились; эти сценарии остаются Not Tested. При смене состава друзей или владельца результаты сеанса не принимались бы. [GAME-1441, GAME-1408, PLAN]

Модуль активируется только через Start. Перехватывает `LeaderboardPresentationController.LeaderboardStateChanged` read-only postfix, без изменения аргументов/результата и без platform patches. По коду при уходе из MainMenu снимает postfix, отменяет HTTP и очищает private RAM; переходы gameplay/replay/Soft Restart в исследовательском сеансе не проверялись. Не вызывает SS Refresh, не меняет страницу, scope, settings или кеш оригинального клиента. Результат — собственный aggregate JSONL, а не raw логи игры. Menu/provider/capture/REST проверены в игре на обеих версиях. [CODE, GAME-1441, GAME-1408]

## 4. Результаты SS Friends Validation

### SS-RES-01 — платформенный список

Существующие IL доказательства используются без повторной декомпиляции этих методов. В 1.40.8 вызывается game `GetUserFriendsUserIds(false)`, в 1.44.1 Legato перечисляет Steam напрямую. Несовпадающие All/Immediate flags не исправляются. Модуль отдельно получает provider readout и Immediate/Immediate, считает total/unique/empty/zero/invalid и симметрическую разность. IDs не сериализуются и не хешируются для хранения. [R1, CODE]

Provider вызывается через уже зарегистрированный `IPlatformFriendsProvider` в menu DI. Если интерфейс недоступен или SS MVID отличается от проверенного, результат Blocked; reflection fallback к полям сессии отсутствует. Сам вызов 1.40.8 provider пересобирает штатный game friends cache по существующему API; модуль не изменяет его элементы и ничего не отправляет в Game Auth. Это не получение исторического списка, уже переданного при оригинальном sign-in. [IL/R1, CODE]

Стабильность проверяется при Start, перед REST и после REST. Даже три совпавших readout не доказывают отсутствие кратковременных изменений между ними; это ограничение наблюдения, не непрерывный мониторинг. Нулевые значения provider выводятся как count, не превращаются в друзей. Для отправки допускаются только валидные nonzero decimal IDs, строго в бюджет; silent truncation отсутствует. [CODE; рекомендация проверки]

Фактический SS-RES-01 на **обеих версиях — Passed**: provider count 9, unique 9, empty/zero/invalid 0; corrected Immediate count/unique 9, симметрическая разность 0. Перед REST и после REST набор стабилен. Это список текущего provider, а не извлечённый historical auth snapshot. Для этого аккаунта flags mismatch не дал наблюдаемого различия; это не опровергает статическое нарушение API contract. [GAME-1441, GAME-1408]

### SS-RES-02 — оригинальная публикация

Снимок принимается только при active/activated original SS view, идентичности опубликованного CurrentState, scope Friends, Loaded/Empty status, совпадении BeatmapKey с текущим выбранным ключом, известной странице 1–12 и прочитанных map ID/hash/difficulty/mode/realm/Hide NA. Остальные состояния пропускаются. Hide NA читается из текущих settings; план запрещает менять его в течение сеанса, но это не исторический request envelope. [SRC-SS, IL-II, CODE]

**Новое ограничение:** `LeaderboardMap` сохраняет info, scores и playerScore, но не `PageMetadata` из v2. `LeaderboardScreenState.CanPageDown` равен разрешённости пагинации scope, в том числе на Empty Friends. Значит, нельзя ни читать из него точный total, ни определять конец списка по стрелке. Модуль вычисляет observed total только для непрерывных страниц от 1 до страницы с <10 строк; поле `authoritativeOriginalTotalAvailable=false` сохраняется явно. Если полный набор кончается ровно на десятой строке, нужна следующая пустая страница. [SRC-SS: LeaderboardMap, LeaderboardScreenState, LeaderboardScreenLoader; IL-II]

SS UI передаёт `scoreMap.Score.Rank` в `LeaderboardTableView.ScoreData`. Поэтому сравниваются original rank и global legacy rank отдельно от вычисленной subset position. Рендеринг не подменяет rank автоматически номером строки Friends. Что именно присылает сервер для `pivot=friends`, устанавливается игровым сравнением, а не названием свойства. [SRC-SS: ScoreSaberLeaderboardCoreViewController.CreateRows]

### SS-RES-03 — anonymous comparison

Варианты: provider+You и corrected Immediate+You; одинаковые наборы не загружаются дважды. Для каждого ответа проверяются принадлежность IDs исходному filter, уникальность player/score, постоянство total и точные 12-row boundaries. Дополнительный вариант без You строится в RAM из полного результата без нового HTTP. Это кандидат семантики, а не утверждение, что оригинальный сервер именно так добавляет You. [CODE]

Модуль сравнивает состав/порядок по Player ID и Score ID, modifiedScore, rank, отдельный You, количество и ties; сохраняет только равенства/числа. Ошибки original snapshot, изменение опубликованной страницы и финальный нестабильный friends snapshot лишают сравнение силы. Повторный Compare не создаёт неограниченные запросы; уже сравнённые контексты пропускаются. [CODE]

## 5. Сравнение оригинального Friends и legacy filter

Получены игровые JSONL обеих версий: **в восьми small-set контекстах расхождений нет**, общий статус — **Insufficient Evidence**. Для выбора Conditionally Equivalent как решения о реализации пока недостаточно контракта и покрытия хотя бы отсутствующего You/пустой выборки/границ пагинации. Исходный public arbitrary-ID smoke и mapping sample рассматриваются отдельно. [GAME-1441, GAME-1408, R1, API-II]

| Сценарий | Текущий фактический статус | Требуемое доказательство |
|---|---|---|
| Состав полного наблюдённого Friends и отсутствие посторонних | Passed: обе версии | Восемь одностраничных контекстов; observed/legacy totals 4/2/1/2 и 3/1/2/1, вне filter 0 |
| Порядок / Score ID / значения / rank | Passed: обе версии | Все page metrics true, mismatchCount 0 |
| You внутри Friends | Passed: обе версии | В каждом контексте одна строка You, совпадает отдельный score; исключение You ломает совпадение |
| Карта без собственного результата | Not Tested | Уже существующая подходящая карта, не новое прохождение |
| Пустой Friends результат | Not Tested | Empty публикация original; запрос пустого filter не нужен |
| Пагинация >1 страницы | Not Tested | Все страницы, а не только экран 1 |
| Ties | Not Tested | Реальные одинаковые modifiedScore; иначе tie-break остаётся неизвестным |
| Точный серверный total v2 | Insufficient Evidence | В display model отсутствует; observed count не является raw metadata.totalItems |

Один прогон не доказывает server merge/replace rules, скрытые/связанные identities, новые realms, будущее поведение legacy и детерминированный tie-break вне выборки. Даже полное совпадение страниц даст максимум подтверждение исследованных условий; Equivalent требует достаточного серверного контракта выбранной реализации. [вывод]

## 6. Ограничения realm, Hide NA, You и rank

- **Realm:** original realm читается из `LeaderboardDetails.RealmId`, а legacy не принимает объявленный realmId. Совпадение default/realm 1 в Research I относится к моменту проверки. Другой realm не объявляется автоматически совместимым; даже совпавший номер/выборка не доказывает будущий routing legacy. [R1, SRC-SS]
- **Hide NA:** legacy contract не объявляет этот фильтр. Локально убрать NA из текущей страницы недостаточно: ломаются total, границы и You. Локальная фильтрация полного набора возможна только после подтверждения modifier semantics и сортировки; сейчас это предложение, а не доказанный контракт. [R1; рекомендация]
- **You:** playerScore и членство в строках — разные сущности. Public personal fallback возвращает результат и global rank, но не доказывает его членство/позицию внутри Friends. Отсутствие You в неполной выборке не означает отсутствие результата. [SRC-BX]
- **Rank:** legacy global rank сохраняется. Для полной, стабильной, подтверждённо отсортированной выборки позицию внутри filter можно определить как index+1. Для страницы после пропущенных/локально отфильтрованных записей такой номер недостоверен. Порядок среди ties должен совпасть с original, а не быть произвольно пересортирован BoardX. [R1; арифметика / условие]

## 7. Mapping legacy response

Первичный источник — `ScoreRow`, `ScoreProfile`, `ScorePlayDetails`, `PlayMatchFields`, `ScoreJson` BoardX; дополнительный — mapper установленного SS 3.4.2. В новой выборке 12 идентичных scores совпали baseScore/unmodifiedScore, modifiedScore, PP, time, misses/badCuts, FC и player identity/name/avatar. Все 12 — без modifiers; это ограниченный sample. [SRC-BX, SRC-SS, API-II]

| BoardX поле | Legacy источник | Подтверждение / ограничение |
|---|---|---|
| Player.ProfileId | leaderboardPlayerInfo.id | Public sample + schema; не выводить из name/Steam ID самостоятельно |
| Name / Profile.Name | leaderboardPlayerInfo.name | Есть; оригинальный SS предпочитает v2 playerNameInGame, отсутствующий в legacy. Равенство всех имён не доказано |
| AvatarUrl | leaderboardPlayerInfo.profilePicture | Совпало с v2 avatar в sample; только валидный HTTPS URL, без auth при загрузке |
| Country | leaderboardPlayerInfo.country | Есть; применить существующую проверку ISO-code, неизвестный — Missing |
| ScoreId | id | Совпало с v2 score ID; держать integer/string точно, без float conversion |
| ModifiedScore | modifiedScore | Совпало; не заменять на baseScore |
| Pp | pp | Raw v1/v2 совпали; original ScoreMap округляет PP для UI. Наличие PP не меняет eligibility карты |
| Accuracy | Прямого поля нет | **Missing как контракт**; общий расчёт не подтверждён, см. ниже |
| Timeset / PublishedAt | timeSet | В sample совпало с createdAt; ISO parsing, неизвестный/невалидный — Missing |
| BadCuts / MissedNotes | badCuts / missedNotes | Совпало; отрицательные/отсутствующие не превращать в 0 |
| FullCombo | fullCombo | Boolean, совпало; отсутствие — Missing, не false |
| Pauses | Нет | **Unsupported**; SS v2 тоже не даёт BoardX pauses |
| BombCuts / WallsHit | Нет | **Unsupported**, не вычислять из FC/misses |
| Modifiers | modifiers | Строка legacy, тогда как v2 mods — массив; отдельный parser после проверки кодов, не скармливать текущему v2 parser |
| MatchFields.BaseScore | baseScore | В sample совпало с unmodifiedScore; не объявлять универсальность всех scoring versions |
| MatchFields.MaxCombo | maxCombo | Есть; не означает maximum possible combo |
| HeadsetId | hmd | Legacy device id; unknown должен остаться unknown |
| Headset / controllers | deviceHmd / deviceControllerLeft / deviceControllerRight | Поля присутствуют; null/missing возможны, enum/name semantics отдельно |
| HasScoreSaberReplay | hasReplay | Серверный boolean; original ScoreMap может выставить true из наличия локального replay. Не путать с server availability |
| Profile.AvatarRevision | Нет | Missing |
| Profile.GlobalRank / CountryRank / TotalPp | Нет в score profile | Missing; score rank/pp — не profile rank/totalPP |
| Prestige / Level / Experience / Socials | Нет | Missing |
| Profile.Realm | Нет | Missing; нельзя записать current realm как подтверждённое происхождение legacy |
| Clans | Нет | Unsupported для этого SS contract; не переносить BL clans |
| BeatLeaderReplayUri / analytics | Нет | Unsupported |
| badges / permissions / role / weight / multiplier | Есть отдельные legacy поля | Не все имеют место в текущей модели; не выдумывать mapping. Weight не равен PP, multiplier не является готовой Accuracy |

### Accuracy — конкретный блокер

В публичном sample `baseScore / v2.maxScore` совпало с v2 accuracy (максимальная разница 0); `legacyMaxScore` не был положительным числом. Это не проверка модифицированных результатов и не универсальная серверная формула. Оригинальный SS `ScoreMap` вычисляет UI percentage иначе: `modifiedScore / (maxMultipliedScore * replayMods.TotalMultiplier) * 100`, с округлением до двух знаков. Его gameplay cache и modifier mapping нельзя заменить одним полем legacy без доказательства. [API-II, SRC-SS: ScoreMap]

`ScoreRow.Accuracy` в BoardX обязательна и валидируется в диапазоне 0…1. Подставить 0 вместо Missing недопустимо. Поэтому даже подтверждение membership Friends не делает legacy готовым production provider: нужна подтверждённая формула/исходные данные либо отдельно согласованное представление unavailable Accuracy. Возможное обогащение через публичный v2 personal endpoint добавит до N запросов на N строк и не является бесплатной заменой. [SRC-BX; вывод]

## 8. Сетевой бюджет и стратегии пагинации

Это арифметическая оценка, не замер latency или размера production-ответов. Обозначения: N — число результатов полного Friends filter; B — установленный предел JSON одной legacy page. В модуле B=256 КиБ, 12 строк/page; такой предел — локальная защитная политика, не обещание сервера. Metadata/личность/friends readout считаются отдельно. [MATH, CODE]

Для visual page p: offset=`10*(p-1)`; первая legacy page=`floor(offset/12)+1`, последняя=`floor((offset+9)/12)+1`. Холодный запрос требует 1–2 GET, до 24 строк и 2B. Цикл количества GET по шести страницам: 1,2,2,2,2,1. При последовательном чтении P экранов с reuse достаточно `ceil(10P/12)` разных legacy pages. Для первых 10 экранов это 9 GET вместо 17 без кеша. [MATH, offline assertions]

| Стратегия | GET и максимальный объём | Reuse / You | Сложность / Normal и Shadow / глубина |
|---|---|---|---|
| Только текущие 10 строк | 1–2 GET, ≤24 строки, ≤2B | Без кеша повторяются границы; отдельный public personal fallback до +1 GET для You | Простой adapter; Normal по спросу, Shadow не должен читать следующие экраны; глубокая p тоже 1–2 GET, но backend latency не измерена |
| Две соседние legacy pages в bounded RAM cache | Те же 1–2 холодных; последовательное новое чтение обычно 0–1 GET | ≤24 строки в page cache; нужны owner/map/realm-policy/HideNA/friends generation/TTL | Умеренная сложность; invalidation и async generation обязательны; deep jump холодный 1–2 |
| Полный небольшой набор | N=0: 0 GET; N>0: ceil(N/12) GET, N строк, ≤ceil(N/12)B | You и filter position из полного набора: +0; отсутствие You достоверно только при полном наборе | Рекомендуемый кандидат при малом N и доказанной семантике; bounded memory; Shadow не делать автоматически при дорогом N |
| Старый блок 100 из legacy pages | Для выровненного 100-block: 9 GET, до 108 строк, ≤9B | Соседние blocks повторно используют граничную page; You вне блока неизвестен, personal +1 не даёт Friends position | Наибольшая цена первого экрана; для малых Friends неоправдан; нельзя просто подать global rank в существующий block index |
| Personal fallback только | До +1 public v2 GET при cache miss; свой response cap отдельно | Собственный score/global rank; нет полного Friends position | Независимый от auth существующий механизм; не определяет Friends состав/total |

Примеры полного набора: N=10/12 → 1 GET; 13 → 2; 25 → 3; 50 → 5; 100 → 9; 128 → 11. Для B=256 КиБ соответственно верхние body budgets: 256/256/512/768/1280/2304/2816 КиБ. Это cap при успешном ответе, не фактически измеренные bytes. [pagination-budget.json]

**Refresh:** отменить старое поколение, очистить page/full-set кеш конкретного owner/map/filter, заново получить snapshot и загрузить только выбранную стратегию. Простая замена отдельных pages при изменившемся total не образует согласованного набора. **Friends change:** инвалидировать membership/You/subset positions всех карт этого snapshot, не только текущий экран. **Отмена:** закрыть публикацию по generation до завершения HTTP; не смешивать позднюю page со свежим набором. [рекомендация]

При длинном filter (>6000 символов) разбить его на batches и объединить отсортированные страницы — уже другой алгоритм с ties/total/duplicate semantics, его не предлагается незаметно включать. Глубокие страницы не требуют считывания всех предыдущих для простого отображения при доказанном server order, но полная Friends position после локальных фильтров и отсутствующий You могут потребовать полного прохода. [рекомендация / ограничение]

Публичные metadata можно кешировать независимо; весь Friends snapshot/результаты, хотя HTTP anonymous, персонализированы и должны оставаться только в owner-scoped RAM. Anonymous transport не делает данные общими публичными metadata. [рекомендация]

## 9. Steam lifecycle в 1.40.8

Research I уже установил выпуск нового web ticket при каждом `GetUserAuthToken`, потерю handle и временный callback без корреляции. В этой итерации выполнен дополнительный **callsite index** всех managed игровых DLL и только BL/SS plugins, без assembly attributes и без исполнения методов. Единственный прямой consumer `SteamUser.GetAuthTicketForWebApi` в этом scope — state machine `SteamPlatformUserModel.GetUserAuthToken`. Иных прямых game consumers `GetAuthSessionTicket`, encrypted ticket или корректирующего `CancelAuthTicket` для этого proof не найдено. Native wrappers сами по себе не являются альтернативным игровым lifecycle API. [IL-II]

Это ограниченное отрицательное доказательство: runtime-generated/reflection/native код вне исследованного scope не исключён. Не найден поддерживаемый способ получить собственный proof с освобождением только собственного handle через штатный provider. Повторный вызов не избегает повторного выпуска; извлечение ранее выданного proof из полей модов запрещено. [IL-II, R1]

Ownership/platform services задаёт game PlatformInstaller, а menu consumer лишь получает ссылки. Runtime подтвердил доступность нужного provider в menu DI; это ещё не доказывает единственность владельца, порядок уничтожения game services и ticket cleanup при перезапуске. Harmony patch платформенного auth не рассматривается. **STEAM-RES-01: Blocked для выбора готовой безопасной интеграции**, статический индекс Passed. [IL-II, GAME-1408; вывод]

## 10. Steam lifecycle в 1.44.1

`IPlatformUser.GetAccessTokenAsync()` публичен; для Steam cache/pending task/sessionTicket принадлежат `PlatformUser`, а не BL/SS/BoardX provider-обёрткам. Cache hit не выпускает ticket; cache miss или незавершённая операция имеют другие эффекты. Поэтому нельзя назвать любой вызов метода чистым чтением готового результата. Модуль Research II этот метод не вызывает. [R1, compiled audit]

Дополнительный IL уточняет границы прежнего вывода о cleanup: метод `PlatformUser.Dispose()` действительно отменяет свой handle и снимает callback, но `SteamPlatform.Dispose()` в установленной DLL вызывает ClearRichPresenceStatus и общий `SteamAPI.Shutdown`, без прямого вызова `PlatformUser.Dispose`. Наличие cleanup метода не доказывает, что он вызовется на каждом Soft Restart. [IL-II, R1]

`MenuTransitionsHelper.RestartGame` вызывает `GameScenesManager.ClearAndOpenScenes` с AppInit setup; обычные переходы открывают/закрывают сцены без доказанного обязательного сброса platform proof. Точная судьба игрового instance/cache и callback registration при Soft Restart, gameplay/replay остаётся **не установлена игровым наблюдением**. BoardX в любом случае не должен вызывать общий Shutdown/Dispose игры, отменять handle или сбрасывать кеш. [IL-II; рекомендация]

Proof создаётся с identity `oculus-xplat-backend`. Документация Valve связывает identity с получателем, а backend verification с publisher credentials. Это не разрешение отправлять proof произвольному второму сервису и не доказательство безопасного reuse в нескольких независимых sessions. Для BL нужен явный ответ оператора о назначении, повторной проверке и lifetime. [VALVE; не установлено для BL]

## 11. Callback interference

Модель основана на существующем IL Research I; новых tickets и реальной гонки не создавали.

| Версия / участник | Подписка и корреляция | Возможное влияние |
|---|---|---|
| 1.40.8 game user model | Callback создаётся на каждый запрос, снимается после ответа/timeout; handle не проверяется | Параллельные BL/SS обращения через общий game API могут принять другой результат; BoardX semaphore не контролирует их |
| 1.44.1 game PlatformUser | Callback регистрируется конструктором, в штатном пути живёт вместе с объектом; handle-check отсутствует | Внешний raw-ticket callback может заменить cached token и завершить общий TCS; при неподходящем состоянии TCS возможен сбой |
| BL / SS | Используют game provider/Legato, а не изолированный разрешённый BoardX listener | Общая игровая callback инфраструктура остаётся общей независимо от своих HTTP cookies/sessions |
| Гипотетический raw BoardX ticket | Даже правильный handle filter защищает только BoardX listener | Чужой listener всё равно получает событие; собственная отмена не возвращает чужой cache в исходное состояние |
| Research II module | Не регистрирует Steam auth callback, не вызывает ticket APIs | Есть только read-only postfix SS publication; он снимается по Stop/transition |

Синтетический mock доставляет label события в два listeners: BoardX listener фильтрует handle, game listener без фильтра всё равно перезаписывает mock cache. Это проверка модели, **не доказательство воспроизведённого дефекта Steam/игры**. Native creation не приравнивается к отмене чужого handle; отдельный механизм влияния здесь — некоррелированный callback. [OFFLINE, IL]

Риски 1.40.8: ресурсная утечка handle на исследованном пути и окно гонки временных listeners. Риски 1.44.1: общий кеш, долгоживущий listener, proof identity и неустановленная фактическая связь cleanup со сменой сцен. Исправлять платформенные обработчики в BoardX или объявлять semaphore достаточной защитой не предлагается. [вывод]

## 12. Оценка безопасных вариантов авторизации

| Вариант | Документированность / обе игры | Независимость / lifecycle | Решение и следующий шаг |
|---|---|---|---|
| A. Штатный provider | Сигнатуры подтверждены раздельным IL; destination/multi-consumer contract не подтверждён | Не требует BL.dll/SS.dll, но зависит от game-owned proof; 1.40.8 не даёт handle, 1.44.1 может выпустить ticket на cache miss | **Blocked** до разрешения proof/lifecycle вопросов; не рекомендован как готовое решение |
| B. Отдельный разрешённый Steam mechanism | Steam API существует, но независимый безопасный game-integrated contract не найден | Собственный handle сам по себе не изолирует callbacks; другого принимаемого BL/SS proof не доказано | **Blocked**; raw ticket не рекомендовать, platform patches исключены |
| C. Read-only API оригинального клиента | BL public WebRequestFactory есть, но не стабильный attributed SDK; SS нужные services internal | Зависимость от установленного мода и его login/transport; session ownership остаётся у мода | **Insufficient Evidence**; запросить поддерживаемый адаптер, не извлекать keys/cookies и не форсировать Refresh |
| D. OAuth стороннего приложения | BL опубликованный confidential flow требует backend; SS PKCE/identity существует, apps approval-only | Может изолировать app tokens, но Friends/BL entitlement destination scopes и native lifecycle не доказаны | BL текущий documented flow не подходит ограничениям; SS **Blocked** для Friends до поддерживаемого scope/approval |

Сетевые ошибки должны отменять только собственный request, не завершать shared platform API. Ошибки identity/entitlement требуют очистки собственного private state. Никакой вариант не даёт права делать server logout. Готового механизма, удовлетворяющего всем текущим ограничениям, не установлено. [рекомендация / итог оценки]

## 13. План проверки подписочных звёзд BL

Проверенная ранее ShowAllRatings серверная логика повторно не исследовалась. Минимальный следующий эксперимент проводится **после** ответа BL по proof/session contract, решения Steam safety и отдельного согласования пользователем. [R1]

Сначала пользователь подтверждает наличие уже активного supporter права и уже включённого ShowAllRatings; выбирает известную unranked карту с рассчитанными положительными stars. Если это неизвестно, безопасная public metadata не различит скрытый рейтинг и нерассчитанный: выбор карты/подтверждение условий действительно требует участия пользователя либо разрешённого read-only entitlement сигнала BL. Не менять настройку автоматически и не считать null/0 доказательством отсутствия права.

1. Зафиксировать game identity через публичный user-info API, без сохранения ID.
2. Anonymous GET точного `GET /leaderboard/{hash}/{difficulty}/{mode}` через отдельный transport без cookies.
3. Ровно одна согласованная попытка создания собственной cookie-сессии. Никакого клиента оригинального BL, чтения cookies, build identity или обхода прав.
4. Проверить identity собственной сессии через согласованный BL read-only identity endpoint; сравнить с game identity в RAM. Сам endpoint и его auth contract подтвердить до запуска, не угадывать по имени.
5. Повторить тот же metadata GET с собственной cookie; сравнить field presence/positive stars и **неизменный status**, не изменяя PP applicability BoardX.
6. Очистить собственную сессию локально без server logout. При доступности подтвердить штатную read-only работу оригинального BL до/после, без специальных прохождений.

Контроли: ranked карта; известная unranked с рассчитанными stars; карта без рассчитанной сложности; anonymous доступ; уже доступный аккаунт без entitlement, если он есть без изменений текущего аккаунта. Последний сценарий иначе Not Tested. Желательно один сеанс с отсутствующим BeatLeader.dll для независимости от оригинального клиента, но временное удаление оригинального мода в текущей итерации не выполнялось и отдельно согласуется.

Успех: identity совпадает, только разрешённая session получает известные положительные unranked stars, status прежний, PP policy прежняя, private metadata не попадают в public persistent cache. Стоп: любой identity mismatch, auth error, unexpected redirect, нарушение штатного мода, неизвестный proof destination или необходимость менять account settings. Тест без доказанной rated control map не может считаться доказательством отсутствия entitlement. [план, не выполнено]

## 14. Открытые вопросы к операторам BL/SS

Проверены официальная SS API reference из Research I, объявление SS о текущем OAuth, официальный developer-resources пример, новые необходимые SS source files, Valve proof identity reference. Не найден ответ, разрешающий BoardX независимый Game Auth либо гарантирующий равенство всех Friends сущностей. Публичный client code не заменяет такое разрешение. [DOC-SS, R1, SRC-SS, VALVE]

**BL блокеры:** одобрение independent read-only Steam/cookie integration и регистрация; рекомендованный proof source/identity на двух играх; разрешение game-owned proof reuse и cancellation ownership; независимость parallel cookies; сигнал действительного entitlement/revocation. Другие открытые вопросы Research I сохраняются, но не раздувают запрос оператору.

**SS блокеры:** Friends source/merge/account-vs-session/You/linked IDs; guarantees legacy-v2 realm/HideNA/order/ties/totals/rank; разрешённый read-only Game Auth без Upload Trust и влияние второй session; expiry/renewal; approved OAuth Friends scope или read-only original-client SDK; точный legacy Accuracy mapping.

## 15. Готовые сообщения разработчикам

Краткие сообщения на английском подготовлены в [operator-messages.md](authentication-ii/operator-messages.md). Они **не отправлены**. В них нет account/friends IDs, credentials, build secrets или приватных ответов. Ответы на вопросы авторизации не блокируют разрешённое anonymous Friends сравнение текущего сеанса.

## 16. Рекомендации по дальнейшим версиям BoardX

- **Уже сейчас:** можно развивать только изолированные исследовательские инструменты, privacy-safe aggregates и офлайн page adapter; в production этой задачей ничего не реализуется. Наличие обязательной Accuracy не позволяет просто подключить legacy JSON к существующему ScoreRow.
- **После игрового сравнения:** при совпадении установить конкретные проверенные realm/HideNA/You/order условия, выбрать bounded full-set или page-on-demand strategy. Не переносить автоматически общий блок100; не хранить personal Friends данные в public persistent cache.
- **Если legacy семантика или mapping не подходят:** сохранить authenticated v2 как основной кандидат, но не реализовывать его до ответа SS и решения Steam safety. Проверить возможность supported OAuth/native contract, не обходить Upload Trust.
- **Необходимость самостоятельной SS auth:** пока **не установлена**. Она не требуется для самого ID filter; возможность обойтись им для настоящего Friends остаётся Insufficient Evidence.
- **Для BL:** сначала конкретный ответ оператора о proof/session/entitlement, затем минимальный эксперимент §13. Штатный game provider и raw ticket сейчас не объявляются безопасным готовым решением.

Ни production Authentication System, ни production Friends не реализованы. Версия BoardX осталась 0.20.1. Самостоятельного launcher, auth implementation, upload/submission и platform callback patches нет. Функциональный коммит не создавался.

## 17. Источники и доказательная база

Уровни: исходники; IL установленной DLL; публичный API/официальная документация; offline synthetic; игровой эксперимент; гипотеза/не установлено. Статус Passed относится только к указанному уровню.

[evidence-sha256.txt](authentication-ii/evidence-sha256.txt) фиксирует UTF-8 текст после удаления BOM и нормализации переводов строк в LF, чтобы fingerprints сохраняли смысл при Windows Git autocrlf. SHA256 DLL в build/install audit вычислены по исходным бинарным байтам.

- **R1:** [Research I](independent-steam-authentication.md), [его доказательная база](steam-authentication/assemblies.txt). Эти файлы сохранены без изменений в Research II; IL первичных ticket/friends handlers повторно не выгружался.
- **SRC-BX:** локальная база `aa7d8e5a276b012d4d404e4194ee66b03f457c94`: `src/BoardX.Core/Models.cs`, `ScoreJson.cs`, `ScoreSaberProvider.cs`, `LeaderboardBlockCache.cs`, `PersonalScore.cs`, `RestSecondaryProvider.cs`; `src/BoardX/ScoreSaberObserver.cs`, `Plugin.cs`, `LocalPlayerSource.cs`.
- **SRC-SS:** [SS commit установленной 3.4.2 `9b90ec327cb902423d180d6d9a8b6d8ba89d06b7`](https://github.com/ScoreSaber/pc-mod/tree/9b90ec327cb902423d180d6d9a8b6d8ba89d06b7): `src/Core/Api/GeneratedModelMapper.cs`, `src/Features/Leaderboards/Domain/ScoreMap.cs`, `Domain/LeaderboardScreenState.cs`, `Services/LeaderboardScreenLoader.cs`, `LeaderboardPresentationController.cs`, `Adapters/LeaderboardCore/ScoreSaberLeaderboardCoreViewController.cs`. Последние пять путей относительно `src/Features/Leaderboards/`. Связь installed build — informational SHA из R1; ключевые контракты сверены с DLL.
- **IL-II:** [1.40.8 publication/lifecycle](authentication-ii/1.40.8-publication-lifecycle-il.txt), [1.44.1 publication/lifecycle](authentication-ii/1.44.1-publication-lifecycle-il.txt); [1.40.8 Steam callers](authentication-ii/1.40.8-steam-callers.txt), [1.44.1 Steam callers](authentication-ii/1.44.1-steam-callers.txt). Только конкретные type/method signatures, тела нужных методов и callsite index; assembly attributes не читались.
- **API-II:** [mapping-sample.json](authentication-ii/mapping-sample.json), 15.12.2026: 3 anonymous public GET; 12 scores сопоставлены в RAM, IDs/response bodies не сохранены. Семантика пользовательского Friends этим не проверяется.
- **MATH/OFFLINE:** [pagination-budget.json](authentication-ii/pagination-budget.json), [offline-results.json](authentication-ii/offline-results.json), [offline source](authentication-ii/offline/Program.cs). Mock labels не являются Steam credentials; native функции не вызываются.
- **CODE/BUILD:** [изолированный probe](authentication-ii/probe/Probe.cs), [comparison logic](authentication-ii/probe/Comparison.cs), [build-audit.json](authentication-ii/build-audit.json). Собран по фактическим DLL двух установок; MSB3277: System.Net.Http 4.1.2/4.2 на обеих, дополнительно System.ValueTuple 4.0.2/4.0.3 на 1.44.1. Warnings не скрыты; menu/provider/capture/REST runtime подтверждён на обеих версиях, остальные lifecycle случаи Not Tested. В игру не копируются framework/dependency DLL.
- **PLAN:** [game-session-plan.md](authentication-ii/game-session-plan.md), [точный install audit 1.44.1](authentication-ii/install-1.44.1.json). Удаляется только отдельный research DLL и при необходимости собственные агрегаты; production DLL не заменены.
- **DOC-SS:** [официальное объявление ScoreSaber OAuth](https://www.patreon.com/scoresaber/posts/scoresaber-2-in-160936135): approval-only apps и developer-resources. [Developer resources `a21bdc00ed945c0fbc0bda353c02300637c9b186`](https://github.com/ScoreSaber/developer-resources/tree/a21bdc00ed945c0fbc0bda353c02300637c9b186), `oauth-example/README.md`: пример использует client ID/secret и localhost web server. Это не готовый native Friends contract. Прочитано 15.12.2026; публикация не закреплена Git SHA.
- **VALVE:** [AuthenticateUserTicket identity contract](https://partner.steamgames.com/doc/webapi/ISteamUserAuth#AuthenticateUserTicket), прочитано 15.12.2026; дополнительные Steamworks docs и ограничения — R1. Dynamic page не имеет установленного commit SHA.

- **GAME-1441:** [агрегаты сеанса](authentication-ii/game-1.44.1-aggregates.json), [сводка](authentication-ii/game-1.44.1-summary.json). Игровая проверка 15.12.2026 по Москве (UTC записи начинаются 14.12 вечером). Четыре контекста, 9 друзей, 4 anonymous GET; IDs/score values/приватные ответы в evidence отсутствуют. После достижения четырёхконтекстного лимита есть дополнительные отклонённые captures с общим reason; они не включены в сравнение и не считаются Passed.
- **GAME-1408:** [агрегаты сеанса](authentication-ii/game-1.40.8-aggregates.json), [сводка](authentication-ii/game-1.40.8-summary.json). Та же дата и ограничения, четыре контекста 3/1/2/1 строки, 9 друзей, 4 anonymous GET, stable final record. Контексты разных сеансов не объявляются уникальными картами: hash намеренно не сохранён.

Общий verdict эквивалентности и безопасного authentication contract не повышается только по совпадению восьми small-set контекстов. Дальнейший минимум — серверные ответы и отсутствующие сценарии; повторять уже подтверждённые readout/малые страницы без новой причины не требуется.
