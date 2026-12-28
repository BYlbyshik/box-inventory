# Сборка и проверки

Команды выполняются из корня репозитория в PowerShell 7. Для первой сборки нужен доступ к репозиториям Google Maven, Maven Central, Gradle Plugin Portal и NuGet.

## Android

Потребуются JDK 17 или 21, Gradle 8.14.3, Android SDK Platform 35 и Build Tools 36.1.0. Задайте `ANDROID_HOME` или передайте путь к SDK через `-Sdk`.

Для разработки выполните команду в каталоге с путём из латинских символов. При первом запуске Android Gradle Plugin создаст локальный ключ разработчика.

```powershell
gradle assembleDebug
```

Скрипт ниже собирает вариант `release` с отключённой отладкой во временном каталоге и проверяет подпись APK. Если Gradle доступен через PATH и SDK установлен в стандартную папку, достаточно запустить `./Build.ps1`.

```powershell
./Build.ps1 -Sdk 'C:/path/to/Android/Sdk' -Gradle 'C:/path/to/gradle-8.14.3/bin/gradle.bat'
```

Результат — `BoxInventory.apk`. Скрипт использует локальный Android debug keystore по пути `$HOME/.android/debug.keystore`. Параметр `-SigningKey` принимает путь к совместимому хранилищу. Ключи подписи в репозиторий не входят.

> [!IMPORTANT]
> Для обновления уже установленного приложения требуется та же подпись. APK из Releases подписан прежним ключом разработчика для совместимости с предыдущими установками. Самостоятельная сборка со своим ключом не обновит этот APK. Сохраните резервную копию данных перед любыми действиями с установкой.

## Windows

Установите .NET SDK 8 или 9 с поддержкой сборки Windows Forms. Для запуска из исходников используйте `dotnet run --project ./Desktop/BoxInventory.Windows.csproj`. Для сборки отдельного EXE выполните команду ниже.

```powershell
dotnet publish ./Desktop/BoxInventory.Windows.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o ./dist/windows
```

Результат — `dist/windows/BoxInventory-Windows.exe`.

## Проверки

```powershell
dotnet run --project ./tests/InventoryChecks.csproj -c Release
```

Тест создаёт три каталога во временной папке, имитирует независимые правки и повторную доставку записей. Он проверяет количество, ID коробки и перенос фото. Затем декодирует QR на предпросмотрах четырёх форматов этикеток и проверяет сохранение темы. Для теста не нужны облачные аккаунты, доступ к локальной сети и принтер.

Проверки Windows также моделируют ответы API DocSpace и GitHub, проверяют цвет углов кнопок в обеих темах, выделение и сохранение прокрутки после вставки строк. Отдельный тест Java проверяет обработку ключа, пути, совпадающих названий папок и одновременного подключения с нескольких устройств.

```powershell
javac -encoding UTF-8 -d ./build/checks ./src/inventory/boxes/DocSpacePath.java ./tests/java/DocSpaceChecks.java
java -cp ./build/checks inventory.boxes.DocSpaceChecks
```

Для проверки HTTP-клиента Android запустите эмулятор с Android 9 или новее. В PowerShell 7.4+ укажите его серийный номер из `adb devices`. Тест выполняется в отдельном процессе, перехватывает только собственные запросы и использует имитации ответов DocSpace и GitHub. Проверяются сравнение версий, адрес загрузки, переходы на CDN, размер, SHA-256, отмена и повторная проверка APK. Сценарии HTTP 403 проверяют различия между ответом API, HTML, подтверждённым лимитом и отказом без подробностей. Тесты сверяют метку ключа, предыдущий успешный шаг, повторный запрос временной ссылки, изоляцию ключа от сервера файлов и отсутствие приватных данных в отчёте. Реальный портал и ключ не требуются.

```powershell
./tests/Test-DocSpace.ps1 -Sdk $env:ANDROID_HOME -Serial emulator-5554
```

Для проверки запуска на Android 14 и новее установите APK поверх прежней версии с тестовым каталогом. Проверьте запуск без хранилища и с сохранённым подключением при недоступном облаке. Введите текст в поиск, дождитесь фонового опроса и проверьте, остались ли текст и фокус на месте. В прокрученной карточке измените количество предмета и проверьте положение строки.

Для проверки на двух устройствах выберите Mesh и введите одну тестовую фразу. Создайте коробку, добавьте предмет с фото, откройте его на втором устройстве. После изменения количества на ПК проверьте ту же наклейку сканером телефона.

## Сторонние библиотеки

- [ZXing Core](https://github.com/zxing/zxing) и [ZXing.Net](https://github.com/micjahn/ZXing.Net) для QR-кодов. [Лицензия](../assets/ZXing-LICENSE.txt) и [уведомления](../assets/ZXing-NOTICE.txt).
- [Bouncy Castle](https://www.bouncycastle.org/) для обмена данными в Mesh. [Лицензия](../assets/BouncyCastle-LICENSE.md).
- [.NET](https://github.com/dotnet/runtime) и ProtectedData для Windows. [Лицензия](../assets/DotNet-LICENSE.txt) и [уведомления](DotNet-NOTICES.txt).
- [Google Play services Auth](https://developers.google.com/android/guides/overview) для входа в Google на Android.

[К описанию приложения](../README.md) · [Подключить общую базу](sync.md)
