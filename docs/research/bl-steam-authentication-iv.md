# BeatLeader Steam Authentication Research IV

BoardX 0.21.4, исходная ревизия `de2d0fa9c9ae0d6746c517aa2dde41d13736e3af`. Windows PCMod, Steam. Независимая авторизация **Blocked**. Публичные данные Skill Triangle проверены частично.

## Steam proof и независимая сессия

| Кандидат | 1.40.8 | 1.44.1 | Решение |
| --- | --- | --- | --- |
| Игровой Steam provider | Путь `SteamPlatformUserModel.GetUserAuthToken` выпускает web ticket с временным callback. Handle отбрасывается, correlation и отмена по handle отсутствуют. | `PlatformUser.InternalGetAccessTokenAsync` использует общую операцию и кеш. Игровой код владеет handle и отменяет его через `TryInvalidateAuthSession`. Общий callback не сравнивает handle. | Blocked. Владение и право передачи game-owned proof в самостоятельную BL-сессию не подтверждены. |
| Собственный web ticket | Valve возвращает handle. Фильтр своего callback не изолирует временный обработчик игры и других потребителей, включая найденный вызов платформенного provider со стороны Legato. | Общий callback игрового `PlatformUser` может обработать чужой результат. Индивидуальный handle этого не предотвращает. | Blocked. Безопасный совместимый способ выпуска не установлен. |
| Другой документированный Steam proof | Steam session ticket обслуживает другой API. Для encrypted app ticket Valve описывает отдельный серверный контракт. | Те же ограничения. | Insufficient Evidence. Приём альтернативных типов BeatLeader не подтверждён. |

Публичный клиент BL использует `POST /signin` с параметрами `provider=steamTicket`, `ticket` и `returnUrl`. Исследованный серверный snapshot проверяет proof через Valve для AppID 620980 и создаёт cookie principal. Это контракт исходников оригинального клиента и сервера. Разрешение на отдельную read-only сессию, её точный audience, официальный endpoint проверки identity, production expiry, refresh, отзыв и сосуществование сессий не установлены. Valve документирует service identity, возврат handle и обязанность владельца отменить ticket. [Клиент BL 3ca9247](https://github.com/BeatLeader/beatleader-mod/tree/3ca9247f7bf672e6cbfb2394b9ac6edac370aaed) · [Сервер BL 1474312](https://github.com/BeatLeader/beatleader-server/tree/1474312940511b2810f403649cae80a15684baac) · [Valve ISteamUser](https://partner.steamgames.com/doc/api/ISteamUser#GetAuthTicketForWebApi) · [Valve AuthenticateUserTicket](https://partner.steamgames.com/doc/webapi/ISteamUserAuth#AuthenticateUserTicket).

Локальная проверка ограничена ссылками на Steam ticket API и платформенные методы в установленных managed DLL. Она дополняет точечный IL Research I–II. Прямой поиск не исключает reflection, нативные вызовы и динамическую регистрацию. [Research I](independent-steam-authentication.md#16-источники-с-закреплёнными-commit-sha) · [Research II](authentication-research-ii.md).

| Игра | Assembly | SHA-256 |
| --- | --- | --- |
| 1.40.8 | PlatformUserModel | `07E513E1C4428E865E599686FA9EDB6CB29F5410EF77B7911585FD4AD3B9864F` |
| 1.40.8 | BeatLeader 0.10.666 | `12BCB5B28C9F3376D9442B27105C023A8325A509BD8DE7462328C5DC684D4840` |
| 1.40.8 | ScoreSaber 3.4.2 | `3992353D7A71B3A8B13BDC63F6905F3CE6337F8FFF423352657A03D19A331BC7` |
| 1.44.1 | OculusStudios.Platform.Steam | `0893E79D29ED2CE3CDA224084EE2E5FD14A2D49EC23EF79671A39395C754033A` |
| 1.44.1 | BeatLeader 0.10.666 | `0192324D8E88848E73A3CFC0ED4CC21A89A7C42E7271FD9778D661C5BB5E3081` |
| 1.44.1 | ScoreSaber 3.4.2 | `05E024B7F025D813799A700BBBB8DCA305D43FC96B738BBA9FED1B82E1EF3D9B` |

В snapshot сервера cookie имеет 30-дневный sliding lifetime. `POST /cookieRefresh` переиздаёт действующую cookie. Это наблюдение по коду, production-срок и эффекты параллельных сессий требуют подтверждения. У `/signout` побочные эффекты шире локального освобождения cookie. [Research I](independent-steam-authentication.md#4-beatleader-authentication).

## Публичные рейтинги

| Контроль | HTTP | Status / leaderboard ID | Stars | Tech | Acc | Pass | Modifiers |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Ranked `7091e07305aab0e1e85f4c292c97750d138a9e4b/Expert/Standard` | 200 | 3 / `1a55e71` | 8.469166 | 4.355116 | 10.09296 | 7.1053724 | `modifiersRating` содержит `ss*`, `fs*`, `sf*`, `bfs*`, `bsf*`. В `modifierValues` есть `ss`, `fs`, `sf` и другие множители. |
| Unranked `a8587d0c94955b4d3e8bf4a699b16eb94a2b4b8a/Expert/Standard` | 200 | 0 / `53f13x71` | null | null | null | null | Нет объекта `modifiersRating`, ключи множителей присутствуют. |
| Qualified `21188327b3132dc86520266314d2dafd6779b250/ExpertPlus/Standard` | 200 | 2 / `4c007xxxx91` | 10.859361 | 9.511619 | 12.200234 | 7.947381 | Объекты рейтингов модификаторов и множителей присутствуют. |

Хеш, difficulty и characteristic совпали с запросом во всех трёх ответах. На контрольной Ranked карте подтверждены отдельные числовые значения в `modifiersRating` и `modifierValues`. Сопоставление с оригинальным пересчётом при изменении скорости остаётся открытым.

| Скорость | Префикс | Stars | Tech | Acc | Pass | Значение в modifierValues |
| --- | --- | --- | --- | --- | --- | --- |
| Slower Song | `ss` | 7.579021 | 4.0293984 | 9.019657 | 5.950364 | -0.3 |
| Faster Song | `fs` | 9.7022915 | 4.653136 | 11.447407 | 8.516813 | 0.4 |
| Super Fast Song | `sf` | 11.370177 | 5.2796335 | 12.960913 | 11.040299 | 0.72 |

Для Unranked анонимный ответ не позволяет различить скрытый и нерассчитанный рейтинг. Подписочный статус, ShowAllRatings и наличие рассчитанных значений учитываются отдельно.

Публичный контроль из первой строки общего рейтинга дал HTTP 200 на `/player/{id}?stats=false`. ID запроса и ответа совпали. `techPp`, `accPp`, `passPp` были положительными конечными числами в том же ответе. Это подтверждает форму публичного профиля без запроса истории. Принадлежность данных конкретному аккаунту и его General context в игре отдельно не проверялась. Автоматическая проверка отклонила запрос с локальным Steam ID из-за передачи персонального идентификатора внешнему сервису. Такой запрос не отправлялся. [BeatLeader API](https://api.beatleader.com/swagger/index.html).

Авторизованные значения, карта с достоверно подтверждённым отсутствием расчёта, контроль Unranked с положительными подписочными звёздами и сравнение поведения оригинальных BL/SS при независимом login остаются Not Tested. Бюджет IV включает семь дополнительных REST GET и ноль собственных login или ticket attempts. Штатные запросы игровых модов в этот счёт не входят.

## Runtime и очистка

BSTestRunner использован на локальной ревизии `9e7bc918bf6b07b0f270baf2e0d982c270d1f9bf` с `--no-yeet fpfc` и штатным режимом Current. Существующий supervisor связывает результат с уникальным запросом, его SHA-256, новым каталогом запуска и PID. Для startup и selection достаточно существующего протокола. Протокол ожидания внешнего Auth Probe и его синтетические тесты отложены, поскольку сценарий независимой auth заблокирован.

| Версия | Сценарий | Проверенный результат |
| --- | --- | --- |
| 1.44.1 | Startup, PID 48484 | MainMenu, terminal completed, callback штатного выхода, exit code 0. |
| 1.40.8 | Selection, PID 40040 | MainMenu и SongCore готовы, карта найдена локально, Solo открыт. Последний этап `all-songs-requested`. Supervisor завершился по тайм-ауту 150 с до выбора точного BeatmapKey. После штатного запроса закрытия окно и процесс завершились. |
| 1.40.8 | Startup, PID 21944 | MainMenu, terminal completed, callback штатного выхода, exit code 0. |

На обеих версиях наблюдались штатные сообщения входа BL и инициализации SS Ludus и leaderboard query service. Состояние Steam identity не измерялось отдельным probe. Публикация оригинального лидерборда и сосуществование с собственной сессией BoardX не подтверждены. Raw logs и собранные установленным BSProfiler материалы остались в игнорируемом каталоге BSTestRunner. Передача этих файлов в репозиторий не выполнялась.

После запусков проверены отсутствие активных одноразовых запросов, пустой IPA/Pending, отсутствие research DLL и соответствие контрольных сумм оригинальных BL/SS исходным. BoardX остался 0.21.4 в обеих установках. Режим BSProfiler оставлен Current. Полного снимка игровых пользовательских настроек до запуска нет. Selection запросил All Songs и ResetFilter через штатные контроллеры, поэтому сохранность состояния фильтров отдельно не подтверждена.

Полный офлайн-набор BoardX прошёл, 578 тестов. Production и BSTestRunner не менялись.

## Условия для 0.22.0

До реализации получить от BL подтверждение независимого read-only клиента, принимаемых AppID и audience, безопасного способа выпуска и точного identity endpoint, а также правил expiry, refresh и изоляции сессий. С Valve или владельцами игровых platform adapters нужно подтвердить корректный жизненный цикл ticket и отсутствие потребителей, принимающих callback другого запроса. Уточнить read-only признак права и поведение при его истечении.

После закрытия gate рассмотреть ограниченную меню сессию со своим хранилищем в RAM, отдельным клиентом с exact-origin и allowlist read-only endpoints, проверкой identity перед чтением private metadata и отдельным кешем с границами account/session generation. При закрытии меню или смене identity отменять операции и очищать локальные ресурсы. Публичные рейтинги и PP eligibility остаются самостоятельными. После проверки эквивалентности General данные игрока можно расширить через имеющийся профиль без дополнительного запроса.
