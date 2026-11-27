# Dive Link для Subnautica: Below Zero

Экспериментальный кооператив для двух друзей в Steam-версии игры под Windows. Код и сборка установщика находятся в этом репозитории.

## Запуск

Оба игрока устанавливают одну версию Dive Link. Хост открывает лаунчер, выбирает «Создать погружение» и загружает игровой мир. Друг выбирает «Присоединиться», указывает адрес хоста и код приглашения, затем загружает свой слот. Для повторного входа используйте прежние слоты. Хост должен быть доступен по UDP на порту 28546. BepInEx 5 входит в установщик и загружает мод при старте игры.

В кооперативной сессии войдите через люк ровно стоящей кабины «Морехода» и подойдите к штурвалу, чтобы сесть за руль. Оба игрока могут находиться в кабине. Право управления получает один водитель. К кабине можно присоединить хранилище и жилой модуль. При сильном крене пассажир держится на месте до выравнивания состава.

Для доступа к общим вещам подойдите к шкафу или другу и нажмите E. Состояние поддерживаемых механик и сценарии, которые ещё требуют проверки, перечислены в COOP-STATUS.md.

## Сборка и проверки

Windows PowerShell или PowerShell 7, локальная Steam-копия Below Zero и компилятор .NET Framework из Windows. При первой сборке скрипт скачивает BepInEx с GitHub и сверяет SHA-256.

~~~powershell
.\build.ps1
.\scripts\Test.ps1
.\scripts\Test-Game.ps1 -GameDirectory 'D:\Steam\steamapps\common\SubnauticaZero'
.\scripts\Test-Game.ps1 -GameDirectory 'D:\Steam\steamapps\common\SubnauticaZero' -Pair
.\scripts\Test-Game.ps1 -GameDirectory 'D:\Steam\steamapps\common\SubnauticaZero' -OtherVehicles
.\scripts\Test-Game.ps1 -GameDirectory 'D:\Steam\steamapps\common\SubnauticaZero' -Recovery
.\scripts\Test-Game.ps1 -GameDirectory 'D:\Steam\steamapps\common\SubnauticaZero' -Expedition
.\scripts\Test-Game.ps1 -GameDirectory 'D:\Steam\steamapps\common\SubnauticaZero' -Catalog -TimeoutSeconds 360
~~~

Скрипты сборки и модульных тестов также принимают параметр -GameDirectory. Готовый файл появится в artifacts/DiveLink-Setup-0.8.exe. Запускайте сетевые тесты по очереди, поскольку они используют игровой порт. Игровые проверки создают отдельные временные каталоги в build и пишут туда журналы и тестовые сохранения.

По умолчанию тесты запускаются в фоне без графики и звука. Для наблюдения в двух окнах можно явно передать -Pair -Visible. Звук у тестовых клиентов отключён в обоих режимах.
