# SaveDrop

[Сайт и инструкция](https://savedrop.ru/) · [Скачать для Windows](https://github.com/SpellbourneDZ/savedrop-landing/releases/latest) · [Code signing policy](https://savedrop.ru/#signing) · [Конфиденциальность](https://savedrop.ru/#privacy)

SaveDrop is an open-source portable Windows client for transferring game settings between PCs. It works offline with ZIP files. The optional cloud service is operated separately and its server code is private.

## Как пользоваться

SaveDrop переносит настройки THE FINALS и ARC Raiders между компьютерами с Windows 10 или 11 x64. Установка и регистрация не нужны.

1. Закрой игры. На вкладке «Сохранить» нажми на карточки нужных игр и выбери «Сохранить в ZIP» или «Сохранить в облако». Для облака задай отдельную фразу из 8–64 символов.
2. На другом ПК запусти игру хотя бы один раз и закрой её. На вкладке «Загрузить» открой ZIP или введи код и проверь список игр. Нажми «Применить настройки».
3. После игры закрой её и выбери «Вернуть прежние настройки», чтобы отменить последний импорт на этом ПК. Последующие изменения в заменённых файлах будут потеряны.

Программа переносит клавиатуру и мышь, чувствительность, прицел, звук и интерфейс. Настройки геймпада остаются на месте. Графика и поле зрения текущего ПК сохраняются по умолчанию. В клубе заранее уточни правила запуска программ и записи файлов.

## Данные

Список игровых файлов задан в [GameSearch.cs](GameSearch.cs). Перед заменой программа сохраняет оригиналы в `%LOCALAPPDATA%\GameSync\Backups`. ZIP хранится без шифрования. Облако используется только по команде пользователя. Код даёт доступ к чтению и замене всего архива. Не используй пароль от других сервисов.

Для удаления закрой программу и удали SaveDrop.exe. Созданные ZIP и резервные копии остаются на диске. Удаляй их только после восстановления нужных настроек. Удаление EXE не удаляет облачные копии.

## Сборка

Нужны Windows x64 и .NET SDK из [global.json](global.json). Выполни в корне этого репозитория

```powershell
dotnet publish SaveDrop.csproj -c Release -o output -p:IncludeSourceRevisionInInformationalVersion=false
Get-FileHash output/SaveDrop.exe -Algorithm SHA256
```

[GitHub Actions](https://github.com/SpellbourneDZ/savedrop/actions/workflows/build.yml) собирает клиент на Windows. Для сборки и локального переноса не нужны ключи или доступ к серверу. У версии 1.1.0 нет цифровой подписи. Сверить SHA-256 можно по файлу `SHA256SUMS.txt` в [выпуске 1.1.0](https://github.com/SpellbourneDZ/savedrop-landing/releases/tag/v1.1.0). Задание подписи запускается только вручную для ветки main и требует подключения SignPath. Сборка не публикует релизы автоматически.

## Лицензия

Клиент распространяется по [MIT](LICENSE). У шрифта [Medeo Sans](https://github.com/DNFDEVS/medeo-font) отдельная [лицензия SIL OFL 1.1](Fonts/OFL.txt). Обложки игр при наличии читаются из кэша Steam на компьютере пользователя. Они не входят в репозиторий или EXE.
