# BoardX — SS Friends Legacy Compatibility Research

Дата: 15.12.2026. База: BoardX 0.20.1, `ebeb756341422b7cd9bfeaf2884ee2cf66000a3a`. Steam, игры 1.40.8 и 1.44.1. Production-код и предыдущие исследования не изменены.

## 1. Executive summary

**Решение: D — доказательств недостаточно для перехода к production.** Legacy остаётся перспективным anonymous Friends adapter, но готовая полная замена оригинальному ScoreSaber Friends не доказана. В отличие от Research II, найден и проверен точный на выборке кандидат Accuracy: `modifiedScore / (leaderboard.maxScore * legacy.multiplier)`. Для 55/55 результатов с положительным multiplier совпали raw double и отображение BoardX. Серверный контракт для всех modifiers/scoring eras и граничных значений multiplier не установлен. [API, FORMAT, SRC-SS; Conditionally Supported]

Формула `baseScore / maxScore` **не универсальна**: из 56 сопоставленных результатов 49 не совпали побитово с raw v2 Accuracy, а три отличались даже после F2. Есть ответ с отрицательными modifiedScore/multiplier и v2 Accuracy 0. Нельзя без контракта расширить правило на этот случай или подставить 0 вместо отсутствующей Accuracy. [API, FORMAT; Confirmed как контрпримеры]

Общий MaxScore уже находится в metadata-ответе, который BoardX получает: дополнительный запрос на игрока не нужен, второй metadata GET только ради MaxScore тоже не нужен. Требуется сохранять существующее поле в модели metadata вместо его отбрасывания. [SRC-BX, API; Confirmed]

Выполнено 33 анонимных ScoreSaber GET, все HTTP 200; 56 пар сопоставлены по Score ID в RAM. Новые проверки дополнили Research II, но не повторяли игровой сеанс: controlled filter >12, duplicates, empty/single result, NA и modifier/scoring counterexamples. Было получено 3 959 215 байт HTTP bodies, включая встроенную публичную схему, без учёта GitHub-исходников; это объём данной серии, не benchmark будущей функции. [API]

Точное server Friends membership, linked identities, другие realms, Friends Hide NA и ties остаются открытыми. Положительные FS-коды в комбинации проверены, чистый положительный бонус и новые chain scoring eras — Not Tested. Ни авторизация, ни игра, ни временный игровой модуль в этой итерации не запускались.

## 2. Результат очистки временных исследовательских модулей

Проверены обе установки в точных местах `Plugins/BoardX.FriendsResearch.dll` и `IPA/Pending/Plugins/BoardX.FriendsResearch.dll`. **Все четыре пути уже отсутствовали**; фактического удаления не потребовалось. Проверка была подготовлена с ограничением точного имени/каталога и сверкой SHA256 с Research II перед любым удалением. Исходники, агрегаты и доказательная база сохранены. Хеши production BoardX, BeatLeader и ScoreSaber до/после проверки не изменились. [CLEANUP; Confirmed]

Исследовательские программы этой итерации выполнялись только offline/через public HTTPS. Сборка и переустановка production BoardX, запуск игр, получение tickets и новые sessions не выполнялись. Единственная компиляция — отдельный .NET console check выражения F2, без Unity/игровых зависимостей и установки в игру.

## 3. Accuracy semantics

### Три разные величины

| Величина | Подтверждённое поведение | Уровень |
|---|---|---|
| API v2 raw Accuracy | JSON `accuracy`, число; semantic algorithm не описан в публичной схеме. В исследованной выборке дробная шкала, без display rounding | API contract + live sample |
| Оригинальный установленный SS 3.4.2 | `Math.Round(modifiedScore / (maxMultipliedScore * replayMods.TotalMultiplier) * 100, 2)`; `FromCodes(mods, false)`; это процент для UI | Исходники pinned installed informational commit, R2 IL |
| BoardX | `ScoreSaberProvider.ParseScore` читает API `accuracy`; UI форматирует `(accuracy * 100).ToString("F2", InvariantCulture) + "%"` | Исходники BoardX |

SS использует game-derived `maxMultipliedScore` и собственную таблицу modifier multipliers. Это не доказанно те же значения, что server `leaderboard.maxScore` и legacy `multiplier`. В текущем main SS есть дополнительные override/fallback paths, но они не заменяют контракт установленной 3.4.2. [SRC-SS, SRC-SS-HEAD]

### Смысл исходных полей

- Legacy `baseScore` совпал с v2 `unmodifiedScore` во всех 56 парах; `modifiedScore` тоже совпал во всех парах. Это score points до/после коэффициентов, а не Accuracy или maxCombo. Полная historical conversion policy сервером не документирована. [API; Confirmed на выборке]
- Legacy `multiplier` — коэффициент модификаторов в response; не текущий combo multiplier 1x/2x/4x/8x. В 54 modifier samples наблюдались коэффициенты от -0.1 до 0.58, с double погрешностями вроде `0.050000000000000044`. Разница `modifiedScore - baseScore*multiplier` по модулю не превышала 0.5 points. Это показывает важность уже выполненного integer rounding, но не устанавливает универсальное правило его округления. [API]
- `maxScore` — общий maximum score metadata конкретной leaderboard. В scores response отдельного `maxScore` не было; 0 таких полей во всех изученных v2 rows. [API, CONTRACT]
- У score есть nullable `version`, но на большей части выборки он отсутствует; присутствующие строки вроде `3.3.17` нельзя без контракта считать game/scoring version. Поэтому выбрать универсальный historical denominator по этому полю нельзя. [API; Insufficient Evidence]

### Проверенная арифметика

Для конечного положительного M и положительного конечного μ проверен кандидат:

```text
candidateRawAccuracy = legacy.modifiedScore / (M * legacy.multiplier)
candidateDisplay = (candidateRawAccuracy * 100).ToString("F2", InvariantCulture)
```

Результат: **55/55 exact raw double, 55/55 F2** среди нормализуемых пар. Для `baseScore/M`: exact 7/56, F2 53/56. Offline форматирование выполнил .NET 10 с тем же выражением, что BoardX; Unity/Mono midpoint behavior отдельным игровым тестом не проверялось. Точные счётчики сохранены в [format-results.json](ss-friends-legacy/format-results.json). [FORMAT; Confirmed для проверенных inputs]

Это не формула, подобранная без контекста: её семейство подтверждено исходниками оригинального SS, где denominator включает applied multiplier. Но использование именно legacy μ вместо client-derived μ и серверные guards/normalization не подтверждены опубликованным серверным исходником. Поэтому общий Accuracy mapping — **Conditionally Supported для положительных валидных inputs**, а обещание универсальности — **Insufficient Evidence**.

### Контрпримеры, влияющие на отображение

Публичный результат с NF, NO, NB, NA: baseScore 249207, modifiedScore 12460, μ≈0.05, M=510715. Raw v2 Accuracy `0.4879433735057709`, BoardX показывает **48.79%**. Наивный baseScore/M даёт **48.80%**. Integer score rounding нельзя отменить заменой modifiedScore на baseScore. Другой такой результат даёт различие **39.62% против 39.61%**. [API, FORMAT]

Результат NF, SS, NA: baseScore 377994, modifiedScore **-37799**, μ≈-0.1, M=510715; API Accuracy **0**. BaseScore/M дал бы 74.01%. Нельзя вывести общий μ≤0 branch только из этого примера. Текущий `ScoreJson.Validate` BoardX отвергает отрицательный score, даже если raw API Accuracy равна 0. Это ограничение существующей модели, не задача на её ослабление. [API, SRC-BX]

### Исторические scoring semantics

27 modifier samples предшествуют cutoff, которым frontend SS помечает legacy accuracy (`2019-05-21T21:27:12Z`). Эта дата — **условие frontend badge**, не доказанный серверный выбор denominator. В старых samples кандидат совпал с текущим M, несмотря на наличие другого `legacyMaxScore`. [SRC-WEB, API]

Replay source SS различает Pre1_40, From1_40_0, From1_40_9 и note scoring types. Это подтверждает существование различий scoring eras, но не доказывает обработку API Accuracy всех этих результатов. Репрезентативных chain/arc исторических пар с надёжно известной game version в текущей выборке нет: **Not Tested**. Не использовать UI cutoff или nullable score.version как неподтверждённый переключатель формул.

## 4. MaxScore sources

| Источник | Поле / тип / единицы | Проверка |
|---|---|---|
| `GET /api/v2/leaderboards/hash/{hash}/{mode}/{difficulty}` | `maxScore`, schema number, в sample JSON integer; score points | Уже используется BoardX для metadata; совпал с by-id на контрольной карте |
| `GET /api/v2/leaderboards/{id}` | тот же общий `maxScore` | Положительный на четырёх картах: ranked и unranked, включая карту без результатов |
| `GET /api/v1/leaderboard/by-id/{id}/info` | `maxScore` | На контрольной карте равен v2 M; typed success schema legacy не опубликована |
| v2 metadata extra field | nullable `legacyMaxScore` | В ответах встречается, но в исследованной typed schema отсутствует; не универсальный replacement M |
| legacy info extra field | `maxScoreEx` | Наличие имени подтверждено; значение/семантика в этой серии не исследованы, использовать нельзя |
| individual score | Отдельного `maxScore` не обнаружено | Не нужен и не предполагается per-player GET ради M |

[CONTRACT, API]

Четыре общих M: 2276195, 449075, 510715, 1336915. Это поля metadata, **не максимальные реально набранные scores**. MaxCombo также не используется вместо M. MaxScore доступен для unranked даже с пустой таблицей. В двух metadata был legacyMaxScore 429550 / 488510 при M 449075 / 510715; не подменять одно другим по названию поля. [API]

M выбирается вместе с hash/difficulty/characteristic; существующая SS интеграция BoardX поддерживает Standard и формирует `SoloStandard`. Другие characteristics и eras надо проверять отдельно. Сравнение default с явным realmId=1 дало одинаковый M; это не тест другого realm. Поле корневое, одно на leaderboard response, но из этого не следует, что один M описывает реальный игровой максимум всех исторических scoring versions. [SRC-BX, API]

`ScoreSaberRankingStatus.LoadMetadataAsync` уже получает нужный v2 hash response, а `ParseMetadata` оставляет лишь status/stars. Будущее изменение: сохранить M, resolved realm ID и нужную версию контракта в `ScoreSaberMapMetadata`. **Дополнительных metadata GET или запросов на каждого игрока для этого не требуется.** Валидировать M>0, finite, integral score points; при отсутствующем/невалидном M — unavailable Accuracy, а не деление или ноль. [SRC-BX; рекомендация]

Кешировать M можно как public metadata, но computed Friends Accuracy должна ссылаться на конкретный M/context generation. Изменение M/realm инвалидирует вычисленные приватные строки. Не добавлять M в недельный persistent cache без политики scoring/realm invalidation; существующий короткий metadata lifetime подходит для первоначального предложения. [рекомендация]

## 5. Modifier compatibility

Сопоставлены 54 modifier pairs и два дополнительных no-mod результата. Все legacy base/modified fields и наборы comma-separated modifiers совпали с v2 unmodified/modified/mods. Разделитель нормализуется только в отдельном legacy parser; сравнение — токенов, не substring. [API]

| Сценарий | Статус / доказательство |
|---|---|
| Без mods | Confirmed на двух новых парах + прежние 12 R2; μ=1, кандидат совпадает |
| Отрицательные NF, SS, NO, NB | Confirmed на публичных pairs, включая комбинации |
| Положительный FS-код в комбинации NF+FS | Conditionally Supported: μ≈0.58 и точное совпадение кандидата; это не чистый положительный bonus |
| Чистый положительный DA/GN/FS bonus | Not Tested: в targeted top sample не найден; positiveModifiers metadata false |
| NA / NF+NA / NF+NO+NB+NA | Confirmed как modifier representation; raw/display кандидат совпадает при μ>0 |
| Исторические scores до frontend legacy cutoff | Confirmed на 27 samples; полный scoring-era contract не установлен |
| Новые chains/arcs / известные game eras | Not Tested |
| μ≤0 / отрицательный modifiedScore | Confirmed контрпример; production mapping Unsupported без согласованной политики |

В установленной SS `FromCodes(..., false)` positive bonuses выключены, NA не уменьшает TotalMultiplier. В legacy samples NA в исторических комбинациях соответствует отличающемуся applied μ. Нельзя пересчитать μ только по актуальной client modifier table и ожидать API parity. Также нельзя считать original SS UI, raw API и BoardX визуально идентичными при исторических modifiers. [SRC-SS, API]

Для production допустим лишь явно подтверждённый mapping валидных полей; не вычислять modifiedScore из baseScore, не восстанавливать μ по округлённому отношению score/baseScore и не выдумывать fallback для μ=0/negative. Полученный μ уже несёт существенную информацию, потерянную после округления score. [рекомендация]

## 6. Hide NA

Legacy представляет No Arrows отдельным токеном `NA` в `modifiers`; v2 — строкой `"NA"` в `mods`. Characteristic `SoloNoArrows` и score modifier NA — разные оси, их не смешивать. [SRC-SS, API]

Публичные v2 Global проверки с одинаковыми sort/limit:

| Контекст | NA до/после на участке | total до/после | Порядок сохранившегося префикса |
|---|---|---|---|
| popular, низкие 50 scores | 15 → 0 | 183920 → 182839 | совпал |
| rankedAt-sort sample, низкие 50 | 21 → 0 | 32297 → 31929 | совпал |

[API; Confirmed для этих public участков]

Это подтверждает исключение NA и изменение total, но не доказывает, что сервер применяет **только** такой предикат во всех случаях. Весь Global не обходился; anonymous v2 Friends не использовался. Friends Hide NA, отдельный playerScore с NA и возможные дополнительные server rules остаются **Insufficient Evidence**. Порядок и global rank выживших строк не должны заменяться произвольным пересчётом global rank. [ограничение]

Предложенный локальный алгоритм допустим только после подтверждения эквивалентности:

1. Получить полный ограниченный legacy snapshot всех разрешённых membership IDs, включая согласованную политику You.
2. Проверить все страницы, total, обязательные поля, уникальность identities, порядок и generation; неполный snapshot не публиковать как полный.
3. Исключить строки с точным токеном NA, сохранив входной server order.
4. Сформировать visual pages по 10 строк, filtered total = число оставшихся строк.
5. Вычислить Friends ordinal по этому полному порядку; хранить original global rank отдельно.
6. Если You был NA — его отсутствие в Friends и отдельный персональный результат трактовать согласно подтверждённому server contract. Не добавлять его обратно в filtered rows через fallback.

Offline проверяет эту арифметику, но не разрешает объявить server equivalence. Фильтрация только текущей legacy page запрещена как полноценная реализация. Для больших наборов без полного snapshot Hide NA не поддерживать молча: явно unavailable/unsupported context. [OFFLINE, рекомендация]

## 7. Realm compatibility

Все новые public responses и R2 игровые сравнения относятся к realm 1. Legacy contract не объявляет realmId. Совпадение default-v2 с realm1 по M и прежним score samples — **Conditionally Supported для наблюдённого состояния**, а не гарантия routing при смене active realm. Другой realm — Not Tested. [R1, R2, API]

Будущий provider должен знать явный realm context. При неизвестном или неподтверждённом realm нельзя отправить незаявленный query и предположить, что сервер его применил. Не смешивать legacy rows с metadata другого realm. До ответа SS переход active realm должен инвалидировать legacy Friends, а не автоматически сохранять поддержку. [рекомендация]

## 8. Недостающие Friends scenarios

Публичные arbitrary-ID tests отделены от оригинального SS Friends. Использовались до 18 уникальных IDs на карту, только из полученных публичных scores; пользовательский friends list не читался и не передавался.

| Сценарий | Public API | Оригинальный SS | Offline |
|---|---|---|---|
| Пустой результат | Confirmed: известный публичный игрок на пустой карте, total 0 | Not Tested | Confirmed: локальная пустая membership без HTTP |
| Отсутствие условного You | Confirmed как известный ID без score на контрольной карте | Not Tested для отдельного оригинального playerScore contract | Confirmed: отсутствие self не заменяется нулевым score |
| Один результат | Confirmed, total 1 | R2 содержит one-row table с You | Confirmed |
| >12 / границы pages | Confirmed на трёх наборах: 18 rows, страницы 12+6, total 18/18 | Not Tested: R2 реальные наборы ≤4 строк | Confirmed: 25 rows, 12+12+1 и visual 10+10+5 |
| Дубликат input ID | Confirmed в каждом 18-ID запросе; результат не удвоился | Не устанавливает server Friends merge rules | Confirmed input dedup/result uniqueness |
| Player/Score identities / global rank / порядок | Confirmed на 54 modifier pairs, вне filter 0, порядок по v2 global rank совпал | R2 Confirmed в восьми small-set контекстах | Confirmed отдельные global/ordinal значения |
| Одинаковые score / tie-break | Not Tested: в paired наборах ties не встретились | Not Tested | Confirmed только сохранение данного порядка, без искусственного сортирования |
| Изменившийся total | Не провоцировался | Not Tested | Confirmed: отклонение смешанного snapshot |
| Неполный ответ / отсутствующие поля | Не провоцировались | Not Tested | Confirmed: reject вместо zero/default |

Результат сравнения membership остаётся R2: Steam Immediate+You совпал с original в восьми контекстах. Новые public проверки не расширяют его до гарантии полного server social graph, linked identities, realm/HideNA или You without score. [R2, API]

Минимальный оставшийся original-client эксперимент: после ответа SS сравнить небольшой полный Friends с NA, карту без You и при наличии naturally >12 результатов — все pages; отдельно playerScore/You и rank. Для ties нужны реально имеющиеся equal scores, создавать их специально не требуется. В текущей итерации этот сеанс не инициировался и действий пользователя не требовалось.

## 9. Итоговый mapping legacy → BoardX

| Данные | Предлагаемый источник / изменение | Статус |
|---|---|---|
| Player ID / Score ID | leaderboardPlayerInfo.id / id, строгое чтение integer/string | Confirmed на paired sample; account-link mapping отдельно |
| Name / Avatar / Country | name / profilePicture / country, существующая валидация display fields | Conditionally Supported; оригинальный SS может предпочитать отсутствующий playerNameInGame |
| Score | modifiedScore | Confirmed field parity; negative historical values Unsupported текущей моделью |
| PP | pp | Confirmed field parity из R2; eligibility берётся из current realm ranking status, не из наличия PP |
| Accuracy | modifiedScore/(metadata.maxScore * multiplier) при валидных положительных полях | Conditionally Supported; общий server contract Insufficient Evidence |
| Time / match base / maxCombo | timeSet / baseScore / maxCombo | R2 mapping; не вычислять missing time/combo |
| Misses / BadCuts / FC | missedNotes / badCuts / fullCombo | Confirmed как соответствующие поля; отсутствие → Missing |
| Modifiers | отдельная токенизация legacy comma string → codes | Confirmed наборы на 56 pairs; новое/неизвестное значение не считать no-mod |
| Device / replay flag | hmd + deviceHmd/controllers, hasReplay | Conditionally Supported; наличие local replay у original клиента не server replay flag |
| Pauses / BombCuts / WallsHit | отсутствуют | Unsupported; не подставлять 0 |
| Profile rank/totalPP/avatar revision/socials/level/clans | не выводятся из score rank/PP | Missing/Unsupported по существующей SS политике |
| Global rank | legacy rank, отдельно от ordinal | Confirmed на pairs |
| Friends position | (visual offset + index + 1) при доказанном непрерывном server order; после local filtering — только из полного snapshot | Conditionally Supported |
| You position | ordinal в полном snapshot либо достоверно известной cached page | Conditionally Supported; personal endpoint даёт score/global rank, не Friends position |

Текущий v2 parser нельзя смешивать с legacy: `scores/metadata.total` и `leaderboardPlayerInfo` не соответствуют `data/metadata.totalItems` и `player`. Нужен отдельный проверяющий adapter. **Пока изменение обязательной Accuracy общей модели не требуется:** сначала подтвердить положительный mapping. Если нужны unsupported historical rows без вычислимой Accuracy — отдельное архитектурное решение с последствиями для всех провайдеров, до реализации. [SRC-BX; рекомендация]

## 10. Предлагаемая стратегия загрузки

### Независимое membership

Отдельный Steam membership source читает только штатные Friends API с одинаковыми Immediate flags и текущую Steam identity на main thread после проверки готовности платформы. Он не зависит от ScoreSaber.dll, не инициализирует Steam, не получает proof и не регистрирует auth callbacks. Его работоспособность на обеих версиях подтверждена corrected readout R2; equivalence server Friends — отдельное условие. [R2; Conditionally Supported]

Unavailable/offline/error не равны пустому списку. Удалять нулевые/невалидные IDs, дедуплицировать в RAM, добавлять You только по согласованному contract. На границе запроса и публикации перепроверять owner/membership generation. Не копировать All/Immediate mismatch оригинального provider. Никакого обязательного получения списка через internal SS DI в production. [рекомендация]

### Small full set и bounded large set

1. Непустой валидный filter отправляется через отдельный legacy adapter. Membership empty обрабатывается локально; `friends=` никогда не используется как пустая выборка.
2. Если полученный filtered total ≤24, полный набор требует максимум двух legacy pages. Это обоснованный initial threshold: не больше worst-case 1–2 GET для visual page 10, а You/total/локальные positions становятся известны сразу. Threshold связан с page size, не с произвольным количеством друзей.
3. Для большего total и Hide NA Off — fetch только legacy pages, покрывающие текущие 10 строк, плюс ограниченный RAM page cache. Не переносить Global block100.
4. Для Hide NA On нужен подтверждённый server-equivalent предикат и полный snapshot; до этого такой context unavailable. Большой набор не сканировать автоматически ради фильтра.
5. Нельзя незаметно обрезать membership или результаты. При превышении protocol/request/body budgets явно показывать unsupported/unavailable с причиной.

Это предложение архитектуры, а не принятый production limit и не реализация. Конкретный согласованный объём должен учитывать открытые серверные gates.

## 11. Сетевой бюджет

Legacy friends ограничен **6000 символами**; формат IDs — decimal 1…20 digits, разделитель comma. Natural limit определяется `sum(id.Length)+(N-1) <= 6000`, а не константой «128 друзей» из research probe. Для 17-digit IDs помещается 333 IDs, включая добавленного You; для 20-digit — 285. Это примеры, окончательная проверка — по фактической строке, без усечения. При добавлении собственного ID он расходует место. [CONTRACT, арифметика]

| Операция | Число GET / данные | Ограничения |
|---|---|---|
| Current 10 rows | 1–2 legacy pages, ≤24 rows | Формула R2, сохранена server order |
| Full set total≤12 / ≤24 | 1 / 2 GET | Уже начатая page переиспользуется |
| Большой visual page, warm total | 1–2 GET; соседний cache может снизить до 0–1 | Personal fallback отдельно |
| You вне page | До +1 public personal GET | Его global rank не становится Friends ordinal |
| Metadata M | +0 при уже полученном metadata; +1 cold existing metadata load | Не дублировать существующий GET и не делать per-player M |
| Hypothetical full 333 results | 28 GET, до 333 rows | Не предлагаем как автоматическую стратегию; дорогой scan требует отдельной политики |
| Global block100 в legacy | 9 GET, до 108 rows | Не использовать как default Friends |

Предлагаемый обычный budget на table load — до 2 score-page GET плюс до 1 You GET и до 1 уже существующего cold metadata GET. Это производная от page geometry/Personal fallback, а не произвольный общий production cap. При смене total/невалидной глубокой странице отменять поколение и запускать явное новое разрешение контекста, не накапливать невидимые retries.

Существующий BoardX transport ограничивает ответ 2 МиБ и request timeout 15 секунд. При reuse его policy верхний body budget двух pages — 4 МиБ, полных 28 pages — 56 МиБ суммарно; это защитные caps, не фактические типичные sizes. Обрабатывать pages поочерёдно, raw JSON отпускать, RAM держать bounded parsed rows. Полный большой scan также может занять 28×15 секунд без общего cancellation/deadline, что неприемлемо считать быстрым menu operation. [SRC-BX; арифметика]

Разбивка filter >6000 в batches потребовала бы объединения order, ties, totals и primary identities; эта серия такого contract не проверяла. Initial proposal при превышении — явная недоступность, не batching и не скрытая потеря друзей. Поддержка больших set расширяется отдельным согласованным алгоритмом.

## 12. Cache и lifecycle

Public M/status metadata остаются в public cache. Anonymous Friends rows и membership — **персонализированные данные**, только owner-scoped RAM. Ключи: provider, Steam owner/resolved public identity, membership generation, map/difficulty/mode, explicit realm, HideNA policy, sort/page size, M-generation. Не сериализовать список, чувствительный URL или постоянные hashes IDs. [рекомендация]

Предложение TTL: page/full-set не дольше существующего двухминутного `LeaderboardBlockCache.Lifetime`; это повторное использование текущей freshness policy, не утверждение о server snapshot lifetime. При Refresh — новый membership readout, invalidate и новая generation. Membership повторно проверяется при открытии/Refresh/возврате из gameplay; постоянный polling не нужен. Account/membership/realm/filter/M change инвалидирует соответствующие private данные и You.

Проверка постоянного total, полного количества, identity uniqueness и order исключает часть смешанных snapshots, но **не доказывает атомарность** при параллельных изменениях с неизменным total. В API не установлен snapshot token/ETag contract для такой транзакции. При замеченном расхождении не публиковать partial как полный; strong consistency без поддержки сервера не обещать. [OFFLINE, ограничение]

Normal загружает по спросу; Shadow с Handoff Off не делает Friends prep. Shadow/Handoff On использует только совместимый актуальный owner/membership/realm/filter/M context и ограниченный budget, не запускает full large scan. Context Handoff не переносит result между владельцами. Уход из меню отменяет HTTP и публикацию; Soft Restart уничтожает собственный private owner. Поздние результаты старой generation игнорируются. [рекомендация, без игрового теста этой итерации]

## 13. Необходимые изменения production

Ниже только перечень будущих изменений. Реализация в текущей итерации отсутствует.

| Компонент | Нужно / почему |
|---|---|
| ScopeResolver | Да: SS Following/Friends сейчас обходится как unsupported. Разрешать Steam owner + membership snapshot, без обязательного SS.dll; unavailable ≠ empty |
| ScoreSaberProvider | Да: route Friends в legacy adapter вместо текущего сообщения «requires authorization», только после gates; v2 Global/Country сохранить |
| REST transport | Да: typed anonymous legacy requests, no cookies/credentials/redirects, общий SS cooldown/queue, byte/deadline/cancellation policy; URL с friend IDs не логировать |
| Отдельный legacy parser | Да: строгие поля/pages/total/IDs/modifiers/M/μ; failure не превращать в zero/default; не расширять v2 parser эвристикой |
| ScoreRow | Не обязательно: при подтверждённом положительном Accuracy mapping можно оставить double. Unsupported historical rows не маскировать; nullable Accuracy потребовала бы отдельного согласования всех провайдеров |
| ScoreProfile | Новая общая модель не нужна: заполнить доступное, недоступное оставить Missing. Не путать score rank/PP с profile rank/totalPP |
| PersonalScore | Да: You score отдельно от membership и Friends ordinal, не восстанавливать скрытый NA обратно в таблицу |
| LeaderboardBlockCache | Да: отдельный bounded Friends snapshot/page cache, не Global block100 и не индексирование Friends по global rank |
| Local Steam player source | Да: переиспользовать существующий LocalPlayerSource и добавить отдельный friends readout, а не дублировать identity discovery |
| UI Table | Да: различать global rank, ordinal и отображаемый номер; передавать context position отдельно от raw score rank |
| You | Да: scoped position из полного snapshot или известной страницы; при отсутствии — Missing, а не global rank |
| Table Settings | Да при согласовании scope: явная Hide NA policy/support indication, без обязательного чтения чужой конфигурации или тихого отключения фильтра |
| Shadow/Handoff | Да: owner/membership/realm/M generation keys, ограниченный prep и приватные caches |
| Lifecycle/diagnostics | Да: отмена/Refresh/Soft Restart, безопасные counts/status/reasons; не записывать list, raw body, sensitive URL или exceptions с URL |

Rank separation не требует автоматически менять общую Accuracy модель. Предпочтительно оставить raw global rank в score и хранить Friends ordinal в scoped snapshot/представлении, аналогично отдельному `ScopeRank` у You. Table получает отображаемую позицию из этого context. Если legacy rows partial, global rank нельзя назвать Friends position. В R2 оригинальный SS отображал rank, совпавший с legacy global rank; это наблюдение не отменяет необходимости различать понятия. [SRC-BX, R2; рекомендация]

PP eligibility и Missing semantics сохраняются. Stars/M/наличие pp не превращают unranked в ranked и не меняют применимость SS PP. Провайдеры и их caches не объединяются из-за одной совпавшей identity.

## 14. Ограничения

- Публичного серверного кода расчёта Accuracy/legacy multiplier guards и полного Friends contract не найдено; schema описывает форму, но не алгоритм.
- 56 pairs — ограниченная выборка, а не полный перебор scoring versions/modifiers. Метка `modern` в evidence означает выборку через sortBy=rankedAt и **не доказывает новую game scoring era**.
- Positive-only bonus, chain/arc era, ties и other realm — Not Tested. Исторический pre-cutoff sample не заменяет scoring-version contract.
- Public Hide NA проверен на двух участках Global; server Friends + Hide NA и You-with-NA этим не доказаны.
- Новые public IDs взяты из публичных score pages, не являются friends пользователя. Никакой игровой original Friends в этой итерации не читался; R2 переиспользуется с прежними границами доказательства.
- Неполные ответы, missing fields, cancellation и changed totals проверены синтетически, без провоцирования повреждений/записи на сервер.
- Новые snapshots не дают гарантии atomicity; изменение той же cardinality может остаться не замечено.

## 15. Итоговая оценка готовности

| Направление | Статус | Уровень / граница |
|---|---|---|
| Accuracy | Conditionally Supported; универсальный contract Insufficient Evidence | 55 positive-μ exact pairs + client formula family; guards и все eras открыты |
| MaxScore | Confirmed как общий metadata source | Нужное поле уже в ответе BoardX; historical maximum semantics не универсализировать |
| Modifiers | Conditionally Supported | 56 code/score pairs; pure positives/new eras Not Tested |
| Hide NA | Insufficient Evidence | Global prefix подтверждён, полный Friends predicate и You не подтверждены |
| Realm | Conditionally Supported для наблюдённого realm 1 | Другие realms Not Tested, legacy routing guarantee отсутствует |
| Friends membership | Conditionally Supported на объёме R2 | Steam Immediate+You совпали в восьми small-set контекстах; server social contract открыт |
| Pagination | Confirmed для public filter и offline slicing | Три набора 18 rows, 12+6; original multi-page Friends Not Tested |
| You | Conditionally Supported | R2 positive cases; original no-result/NA behavior Insufficient Evidence |
| Rank | Confirmed global legacy rank; ordinal Conditionally Supported | Не смешивать global/ordinal/UI/You; ties Not Tested |
| ScoreProfile mapping | Conditionally Supported | Доступные поля + явные Missing; in-game name precedence не гарантирован |
| Cache | Conditionally Supported как proposal | Offline integrity/generation; production lifecycle не реализован и не проверен |
| Network budget | Confirmed арифметически, policy требует согласования | 12→10, threshold24, 6000-char protocol bound; latency не обещается |

**К BoardX 0.21.0 — ScoreSaber Friends переходить как к полной готовой реализации пока нельзя (вариант D).** Основание — не отсутствие MaxScore или необходимость per-player Accuracy GET: эти направления существенно прояснены. Блокеры — утверждение общего Accuracy contract/edge policy, realm/HideNA/You и достаточное membership/order соответствие выбранному объёму.

Для следующей итерации предлагается сначала согласовать ограниченный объём: Steam, Standard, подтверждённый realm, Hide NA Off, валидные положительные μ/M и nonnegative score, явная недоступность остальных случаев; page-on-demand и полный набор при total≤24. Это ещё **не выбор B**: сначала SS должен подтвердить необходимые semantic guarantees либо быть получено дополнительное целевое доказательство.

Действительно нужны: ответ SS о формуле raw Accuracy (включая μ≤0, integer rounding, legacyMaxScore/scoring eras), default realm/legacy routing, точном Friends membership/You и Hide NA. После этого — один узкий original SS comparison для отсутствующих случаев, без новых прохождений; pure positive/scoring-era публичные samples только при наличии конкретной контрольной карты. Повторять обычные positive-μ pairs, provider readout R2 и прежние small Friends pages без новой причины не требуется.

## 16. Источники и доказательная база

Уровни доказательства в тексте: SRC — pinned исходники; API — анонимный live response/public schema; R1/R2 — ранее сохранённое исследование; OFFLINE/FORMAT — синтетические/численные проверки; recommendation — ещё не реализованная архитектура. Новых игровых экспериментов нет.

- **R1:** [Independent Steam Authentication](independent-steam-authentication.md), [evidence](steam-authentication/evidence-sha256.txt), commit `ebeb756341422b7cd9bfeaf2884ee2cf66000a3a`.
- **R2:** [Authentication Research II](authentication-research-ii.md), commit `4d95b191988129c06fcbbcb1c3a2c74382f8f4e3`; предыдущие игровые пары, budget и restrictions не переинтерпретируются как новые тесты.
- **SRC-BX:** база BoardX 0.20.1: `ScoreSaberProvider.cs`, `ScoreSaberRankingStatus.cs`, `ScoreSaberMapMetadata.cs`, `RestRatingMetadataProvider.cs`, `ScoreJson.cs`, `Models.cs`, `ScopeResolver.cs`, `PersonalScore.cs`, `LeaderboardBlockCache.cs`, `LeaderboardHttpTransport.cs`, `LocalPlayerSource.cs`, `UI/BoardTable.Columns.cs`.
- **SRC-SS:** [installed informational commit 9b90ec327cb902423d180d6d9a8b6d8ba89d06b7](https://github.com/ScoreSaber/pc-mod/tree/9b90ec327cb902423d180d6d9a8b6d8ba89d06b7), `src/Features/Leaderboards/Domain/ScoreMap.cs`, `src/Core/Gameplay/ScoreSaberGameplayModifiers.cs`. Связь с DLL и типы — R1/R2; новая декомпиляция auth не выполнялась.
- **SRC-SS-HEAD:** [f985c35500f65b8c831dd1927b7ed0997b1a8f1b](https://github.com/ScoreSaber/pc-mod/tree/f985c35500f65b8c831dd1927b7ed0997b1a8f1b), те же ScoreMap/Modifiers и `src/Features/Replays/Format/ReplayScoringTypes.cs`. Current main не принят за installed API.
- **SRC-WEB:** [website 0dbe91546f34a941077ef38ffa762612167cd07f](https://github.com/ScoreSaber/website/tree/0dbe91546f34a941077ef38ffa762612167cd07f): `src/shared/format/helpers.ts`, `src/modules/scores/score-stats.tsx`, `src/modules/scores/leaderboard/leaderboard-scores-table.tsx`. Файловые ссылки и SHA — [sources.json](ss-friends-legacy/sources.json).
- **CONTRACT:** [ScoreSaber API reference](https://scoresaber.com/api/docs/), snapshot 15.12.2026, только необходимые public routes/fields в [public-contracts.json](ss-friends-legacy/public-contracts.json). Документация динамическая, Git SHA не установлен. Legacy typed success body и точные формулы не описаны.
- **API:** [api-study.json](ss-friends-legacy/api-study.json), [дополнение no-mod/positive search](ss-friends-legacy/positive-sample.json), [study-summary.json](ss-friends-legacy/study-summary.json), [request plan](ss-friends-legacy/request-plan.md). Сохранены публичные численные метрики и aggregates, без Player/Score IDs и request URL с filter. Основные 29 + targeted 4 = 33 GET, budget36 не превышен, retries/rate-limit bypass отсутствуют. Все ответы 200.
- **OFFLINE/FORMAT:** [offline checks](ss-friends-legacy/offline_checks.py), [20 027 assertions](ss-friends-legacy/offline-results.json), [.NET format check](ss-friends-legacy/format-check/Program.cs), [56-pair format result](ss-friends-legacy/format-results.json). Нет Steam/API calls в offline программах; real ties/server behavior ими не доказываются.
- **CLEANUP:** [cleanup.json](ss-friends-legacy/cleanup.json), четыре отсутствовавших module paths, protected assemblies unchanged. Raw private logs/credentials и оригинальные assembly attributes не читались.

Контрольные суммы сохраняемых текстовых evidence вычислены по UTF-8 с LF после удаления BOM; DLL SHA из прошлых исследований остаются бинарными. Production остаётся **0.20.1**, моды не переустанавливались, игры не запускались, аккаунты/настройки не менялись.
