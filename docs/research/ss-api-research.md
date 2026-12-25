# SS API Research — scoped rank и бюджет запросов

**You: можно убрать отдельный Personal GET при подтверждённой сессии. Around You: точный переход на произвольную Country/Friends-страницу пока не подтверждён.** В обоих фильтрах `playerScore.rank` был глобальным. Country pivot вернул правильную обычную страницу в выборке из одной страницы. На WAKE UP совпали три результата v2 Friends и Legacy, поэтому для этого размера экономии GET нет. [Обезличенные результаты](ss-api-research/runtime-1.44.1.json).

Один сеанс Steam PCVR 1.44.1 от **25.12.2026**. 1.40.8 — Not Tested. Производственный BoardX `0.26.4`, ревизия `cef0dce77c34a6342ab95188a453e5febefb6d6a`. `tools/Pack-BoardX.ps1` и Authentication Research I/II были в рабочем дереве до начала.

## Ручная проверка

1. Владелец штатно запускает Steam PCVR 1.44.1. Supervisor сверяет применение заранее ожидавшего обновления SS 3.5.7, исследовательскую DLL и PID. В Mod Settings → **SS API Research** нажать **Prepare public score reference**. Два публичных GET подтверждают собственные результаты на Gee **Hard / Standard** и MATT DOE – WAKE UP **Expert+ / Standard**. До этого proof и auth POST отсутствуют.
2. В Solo открыть оригинальные BL, SS Global/Country/Friends и BoardX на согласованных картах. Запомнить работающие таблицы, realm, Hide NA, число/порядок результатов друзей и наличие собственного результата на WAKE UP. Для сравнения API применяется realm 1, score-desc, Hide NA Off. Настройки оригинальных модов оставляются как есть. Подтверждать parity можно только для совместимого режима.
3. Вернуться в исследовательские настройки и один раз нажать **Tables checked: run once**. При `Matrix finished` повторить те же штатные проверки и нажать **Recheck Steam Friends after the run**. При ошибке принести краткий статус, без нового запуска. Закрыть игру после сверки результата с текущим PID.

Владелец предоставил WAKE UP, добавил карту в свою библиотеку, выполнил подготовку и запустил матрицу. До неё SS Friends на WAKE UP показывал владельца и ещё двоих. После опыта владелец подтвердил те же строки. Gee до запуска матрицы не открывали. После опыта владелец проверил на Gee BL, SS Global/Country и BoardX. Полной ручной пары до/после по Gee нет. Hide NA в оригинальном интерфейсе отдельно не зафиксирован, оба API сравнения выполнялись с Hide NA Off.

## План и паспорт окружения

- C1 **Gee** (`4da4b`), hash `bf6650ecd26f885fc78efe56fd29468796bc0b35`, лидерборд `841160`, `SoloStandard/5`, realm `1`. Исторический Global rank `158` из Authentication Research II используется для выбора сценария. Свежий Personal перепроверяет score и rank.
- C2 **MATT DOE – WAKE UP** (`cbcf`), hash `8a1df046ce6737d7199676990fc19b78e067a3eb`, лидерборд `283461`, `SoloStandard/9`, realm `1`. Карта выбрана владельцем. Публичные метаданные подтвердили Ranked и `maxScore=1024995` для сравнения Legacy Accuracy. [BeatSaver](https://beatsaver.com/maps/cbcf) · [Публичный SS leaderboard](https://scoresaber.com/leaderboard/283461).
- Входной SS `3.5.7.0+1a202f0b46def6d2086df80788ec0ead266fd91a` находился в пользовательском IPA/Pending, а активной `ScoreSaber.dll` до запуска не было. Проверены точечные вызовы нового DLL: игровой `GetAccessTokenAsync`, зарегистрированный `GamePlatformAdapter`, источник Steam Friends, `AuthenticateGame`, заголовки `x-session-id` / `x-session-key` и hash route `includePlayerScore`. Переиспользованы контракты OpenAPI 2.0 из Research II. [Research II](ss-authentication-research-ii.md) · [Зарепиненный PC client](https://github.com/ScoreSaber/pc-mod/tree/1a202f0b46def6d2086df80788ec0ead266fd91a).

| Артефакт 1.44.1 | SHA-256 | MVID |
|---|---|---|
| `BoardX.dll` | `853F0DCA81012AEC2C2BD9637931F8A1872323D679BB592C3DDB2173D6E1E7DF` | `49ad21d8-8c69-41e8-ba37-bfaa1eeb0979` |
| `BeatLeader.dll` | `0192324D8E88848E73A3CFC0ED4CC21A89A7C42E7271FD9778D661C5BB5E3081` | `0be88962-0ba2-495c-80c5-418ad15078c1` |
| `ScoreSaber.dll`, входной Pending | `BEB0B50B6DAD0DF5657785A7F3B09840CBFD8FB177C788ACF9C6E4C973AD0C94` | `491ba943-15a3-41bb-8ad8-49c01531fc6d` |
| `ScoreSaber.pdb`, входной Pending | `E627DD5DE5EC312B55CE84F03A88E7D20C2B49B294FA16D0C878F6E4FE6C4B8A` | — |
| Steam provider | `0893E79D29ED2CE3CDA224084EE2E5FD14A2D49EC23EF79671A39395C754033A` | `567f213d-f172-4441-be1d-cceff1e439ec` |
| `BoardX.SSApiResearch.dll` | `941C1CC7004DDD8B501704F77C143434072C77B5A95954780061F9C0C504A8FB` | `4b8b2e9c-0878-42bb-9348-f9731c2ea049` |

| Запрос в сессии | Согласованный порядок |
|---|---|
| Q1 | Gee Global page 1 / limit 100. Exact viewer и score, сравнение отдельного результата и `data`. |
| Q2 | Gee `scope=country` page 1 / limit 100. Одна следующая сотня только при отсутствии You и фактическом Country total `101…200`. |
| Q3 | WAKE UP `pivot=friends` page 1 / limit 100. Один публичный Legacy page 1 / 12 с существующей формой фильтра BoardX при локальном числе друзей ≤11 и наблюдаемом v2 total ≤12. |
| Q4 | Gee `pivot=player&scope=country` page 1 / limit 10 только при отсутствии подтверждённого scoped `playerScore.rank`. Одна попытка. Сверка с фактическим срезом обычных блоков. |
| Q5 | При прошедшем Country Q2 один явный country code page 1 / limit 100. Это проверяет эквивалентность текущему фильтру BoardX в наблюдаемом блоке. Код страны не включается в агрегат. |

Все v2 scores GET отправляют `includePlayerScore=true`, `sort=score`, `sortDirection=desc`, `realmId=1`. Только последовательные вызовы. Верхняя граница одного прогона — один дополнительный proof, один POST, шесть авторизованных GET. По публичной квоте резервированы два Personal GET и один Legacy GET. До игрового сеанса выполнены один публичный SS metadata GET для WAKE UP и два чтения BeatSaver metadata, включая структурированный повтор для hash после ограничения формата вывода. Если учитывать оба провайдера, максимум шесть публичных GET. Исторический анонимный `401` не повторялся.

## A. Scoped rank и Around You

Позиция означает 1-based ordinal в обычной полной выборке. `page10=(ordinal-1)/10+1`, `block100=(ordinal-1)/100+1` с целочисленным делением. Ordinary и pivot проверяются по порядку Score IDs, границе страницы и metadata. Когда Global rank и ordinal различаются, равенство `playerScore.rank` одному из них даёт различающее наблюдение.

| Scope | Карта | You в `data` | Global | `playerScore.rank` | raw row rank | ordinal | page10 / block100 | Вывод | GET |
|---|---|---|---:|---:|---:|---:|---|---|---:|
| Global | Gee Hard, realm 1 | Нет, первый блок 100 | 158 | 158 | — | Вне блока1, индекс не проверялся | `16 / 2` по действующему Global rank contract BoardX, срез не запрашивался | Global | 1 |
| Country | Gee Hard, realm 1, Off | Да | 158 | 158 | 158 | **7** | **1 / 1** | Global, разница 151 | 1 + 1 parity + 1 pivot |
| Friends | WAKE UP Expert+, realm 1, Off | Да | 768 | 768 | 768 | **3** | **1 / 1** | Global, разница 765 | 1 + 1 публичный Legacy |

`scope=country` и явный country code вернули те же 10 результатов в том же порядке, total 10 и тот же rank. Вторая сотня не понадобилась. `pivot=player&scope=country` вернул HTTP 200, `page=1`, `itemsPerPage=10`, `totalItems=10`, `totalPages=1`. Все 10 Score IDs совпали с обычным порядком, окно началось с ordinal 1. Первая строка имела raw rank 58, строка You и отдельный `playerScore` — 158. **Aligned ordinary page в одно­страничной выборке.** При такой выборке centered window и обычная страница могут совпасть. Прямой переход при целевой странице >1 и использование pivot в обычном кеше блоков100 остались непроверенными.

Friends v2 и Legacy совпали по total 3, owner visibility, membership, порядку и Score IDs. В v2 не было участников вне локального Steam-фильтра с owner. У 3/3 совпали raw rank, PP и признак replay. Accuracy совпала с текущей legacy формулой `modifiedScore/(maxScore*multiplier)` с допуском `1e-6`. Большие наборы, другая realm, ties, no You/no result, Hide NA On, linked IDs, server-side snapshot policy и межстраничные границы остались Not Tested.

## B. Сокращение запросов в BoardX

Счётчики ниже относятся к первичной таблице и You. Независимые metadata, аккаунт, аватары, secondary enrichment и оригинальные клиенты имеют собственные затраты. Существующие production вызовы прослежены через `LeaderboardSession`, `LeaderboardBlockCache`, `PersonalScoreLoader`, `RestSecondaryProvider`, `ScoreSaberFriendsLoader` и текущие REST-контракты. [REST](../api-contracts.md) · [ScoreSaber Friends](../scoresaber-friends.md) · [Country и позиции You](../scopes-shadow.md).

| Сценарий | Сейчас | Возможность и условие |
|---|---|---|
| Global/Country, cold block100, You вне `data` и personal cache | 1 scores GET + 1 Personal GET | 1 scores GET с отдельным `playerScore` при exact viewer/score, достаточных полях и поддерживаемой сессии. Scoped rank остаётся отдельным фактом. |
| Тот же блок содержит You или свежий совместимый Personal кеш | 1 GET для cold блока. Свежий блок из кеша плюс известный You дают 0 сетевых GET | Дополнительный трафик You уже 0. |
| Around You с известным ordinal или обычной страницей | 0 lookup при точном совместимом кеше. Обычный GET целевого блока при промахе | Использовать verified ordinal с тем же provider/scope/owner/realm/filter/sort. Точный pivot мог бы дать 1 on-demand lookup. Может остаться +1 GET для обычного блока100, если pivot не заполняет действующий формат кеша. |
| Friends ≤12, cold снимок | 1 Legacy GET. Personal отсутствует, если полное множество уже определяет You/NotFound | 1 v2 GET. Замена формата и устранение legacy ACC mapping сами по себе не уменьшают число GET для малого полного набора. |
| Friends 13–24, cold полный снимок | 2 Legacy GET, блоки по 12 | 1 v2 GET до 100 при отдельной приёмке эквивалентности. Для >24 текущий код с Hide NA Off запрашивает 1–2 перекрывающие страницы и при cold может сначала получить page 1 ради total. Hide NA допускает локальную фильтрацию только для полного набора ≤24. |
| Auth и размер | Текущий SS pipeline публичный | Один дополнительный exchange на старт сессии — измерение опыта, а не установленная production частота. Size overhead `playerScore` отдельно не измеряется повтором идентичного запроса. |

Точные минимальные поля личной строки — совпадающая identity и идентификатор скора, modifiedScore, конечная accuracy в `[0,1]`, допустимые PP/rank/modifiers; PP показывается согласно статусу ранжирования карты. Время, full combo, replay, profile, device, unmodifiedScore/maxCombo и поля сопоставления сверяются по production parser с учётом optional/nullable. Global raw rank для You в отфильтрованной выдаче сам по себе не показатель позиции.

**Подтверждённая экономия Q1 — `2 → 1` GET для cold блока с You вне первой сотни при готовой сессии.** `playerScore` подтвердил точный viewer и score и прошёл проверку основных числовых полей. На Q1–Q3 совпали типы и значения accuracy, PP, createdAt, mods, fullCombo, hasReplay, device, unmodifiedScore, maxCombo, badCuts, missedNotes, personalBest. `legacyHmdId` был `null` в обоих источниках. Профиль содержал имя, страну и avatar, role был `null`. Сырые значения профиля и его полное равенство не фиксировались. В Country и Friends You уже лежал в обычном блоке. Экономия вне блока для этих двух Scope остаётся Not Tested.

| HTTP операция | Код | мс | Байты тела | Строки |
|---|---:|---:|---:|---:|
| Personal Gee | 200 | 409 | 680 | 1 |
| Personal WAKE UP | 200 | 305 | 699 | 1 |
| Game Auth | 201 | 983 | 100 | — |
| Q1 Global 100 | 200 | 301 | 72 119 | 100 |
| Q2 Country 100 | 200 | 319 | 7 804 | 10 |
| Q3 Friends 100 | 200 | 319 | 2 909 | 3 |
| Legacy Friends 12 | 200 | 352 | 1 743 | 3 |
| Q4 Country pivot 10 | 200 | 376 | 7 803 | 10 |
| Q5 явный country code 100 | 200 | 333 | 7 804 | 10 |

Это одиночные измерения от начала Send до чтения/разбора ответа. В малом Friends v2 занял на 1 166 байт больше Legacy при том же одном GET. Разница миллисекунд не устанавливает выигрыш скорости. Для обычного блока без `includePlayerScore` отдельный контроль не собирался. Измеренный exchange даёт дополнительный POST и почти секунду перед первым запросом. Частота и задержки повторной авторизации в production неизвестны.

**Порядок дальнейших решений.** Сначала прототипировать переиспользование проверенного `playerScore` для You при уже готовой сессии, с проверками происхождения, nullable-полей и обычным fallback при ошибке. Для Around You сначала брать подтверждённый индекс из совместимого обычного блока. При отсутствии позиции нужен следующий отличающий тест Country pivot с фактической страницей >1. Он должен показать либо совпадение 10 строк и независимой `metadata.page`, либо контракт точной позиции, позволяющий вычислить страницу за один запрос. До такого результата оставлять переход недоступным при неизвестной позиции. Для Friends сохранить Legacy и отдельно проверять размер, Hide NA и parity. Причина для проверки v2 при большем наборе — возможное сокращение нескольких Legacy GET до одного, а не наблюдаемая экономия на трёх строках.

## C. Авторизация, проверка и очистка

**Экспериментальный GO для изолированного API на 1.44.1 с SS 3.5.7.** Один штатный game-owned proof, один Game Auth `201`, пять авторизованных GET `200`, один и тот же PID/run/MVID/SHA. Публичных GET было четыре к SS и два к BeatSaver, вместе шесть. Второй Country-блок не требовался. Отсутствовали повторы и дополнительные сессии. Девять Steam Friends совпали с readout официального provider и оставались тем же локальным множеством до и после. Оригинальный Friends на WAKE UP сохранил те же строки по ручной сверке. Gee проверен вручную после опыта, исходная ручная baseline отсутствует. Вывод о production lifecycle, linked IDs, expiry/renewal, параллельности и 1.40.8 не сделан.

| Проверка | Статус |
|---|---|
| Точечный IL SS 3.5.7 и fingerprint platform | Static Verified |
| Изолированная Release DLL 1.44.1 | Passed, 0 ошибок, 1 предупреждение MSB3277 об `System.Net.Http`, как у Research II |
| SS API офлайн, Auth Research II офлайн | Passed, 47 и 60 проверок |
| Production regression, Live исключены | Passed, 780 из 780 |
| Staging / runtime preflight | Applied. BSIPA разместил ожидавшие пользовательские SS DLL/PDB в Plugins по исходным SHA. PID/MVID/SHA research DLL проверены. |
| Independent Personal | Passed. Gee `200`, 409 мс, 680 байт, rank `158`. WAKE UP `200`, 305 мс, 699 байт, rank `768`. Steam и SS ID точно совпали, публичная страна согласована между эталонами. |
| Live proof / auth / GET | Passed, exact viewer на Q1 и отдельный score в каждом из трёх основных ответов. |
| Сосуществование | Passed для наблюдавшегося WAKE UP Friends и локального snapshot. Gee после опыта работает, сравнение до/после на Gee — Not Tested. |
| Deep Country pivot / Friends >12 / другая версия игры | Not Tested. |
| Cleanup | Passed. После штатного выхода убраны только временная DLL и research manifest/claim/results. SHA-256 BoardX, BL, SS 3.5.7 и оригинального PDB совпали. Переданный владельцем WAKE UP остался в его библиотеке. |

```powershell
dotnet run --project docs/research/ss-api-research/offline -c Release -p:NuGetAudit=false
dotnet run --project docs/research/ss-authentication-ii/offline -c Release --no-restore
dotnet test tests/BoardX.Tests/BoardX.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName!~Live'
dotnet build docs/research/ss-api-research -c Release -p:GameVersion=1.44.1 -p:GameRoot='<установка 1.44.1>' -p:NuGetAudit=false
```

Supervisor принимает `-Action Stage|Arm|Read|Clean -GameRoot <установка> -ProbeDll <результат сборки>`. Использует отдельный идентификатор BSIPA, одноразовый атомарный manifest с конкретным PID, MVID, SHA-256 и сроком 15 минут. Установка через IPA/Pending. Требует совпадения файлов оригинальных модов. После аварии автоматических повторов нет. Очистка после закрытия игры удаляет только проверенную временную DLL и выделенные артефакты исследования. [Supervisor](ss-api-research/supervise.ps1).
