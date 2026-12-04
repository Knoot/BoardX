# Лицензии

Проверено 2026-12-04 по repository license metadata GitHub:

| Компонент | Лицензия / использование |
|---|---|
| LeaderboardCore | GPL-3.0, прямое использование публичных типов из DLL; [лицензия закреплённого commit](https://github.com/rithik-b/LeaderboardCore/blob/196278fac67fe2f98aeadaa3d5aee9561fecd8aa/LICENSE) |
| BeatLeader server | MIT, [1474312 LICENSE](https://github.com/BeatLeader/beatleader-server/blob/1474312940511b2810f403649cae80a15684baac/LICENSE); изучение API, код не переносился |
| ScoreSaber PC client | MIT, [875564d LICENSE](https://github.com/ScoreSaber/pc-mod/blob/875564d27c0989030c5202267ccf0ea9addcd87a/LICENSE); код не переносился |
| MultiLeaderBoard | MIT заявлена в спецификации; источник не копировался, отдельная повторная проверка лицензий ассетов не проводилась |
| AS Reloaded backend | GitHub license endpoint вернул 404; лицензия не подтверждена, код не копировался |
| Newtonsoft.Json | MIT, NuGet 13.0.2 используется для сборки/тестов; DLL не включается в установочный набор |

Для собственного кода BoardX выбрана GPL-3.0-only, полный текст — [LICENSE](../LICENSE). Решение принято консервативно с учётом использования GPL LeaderboardCore; оно не предполагает перелицензирования сторонних компонентов. Ссылки/API-исследования не превращаются в копирование серверной реализации.

BSIPA/BSML/SiraUtil/Unity/Zenject — внешние reference assemblies, не вендорятся и не распространяются BoardX. Третьесторонние исходники, иконки, картинки, аватары и прочие ассеты в проект не переносились. Перед будущей упаковкой сторонних файлов требуется отдельная проверка их лицензий и notices; текущий build только создаёт собственные DLL.
