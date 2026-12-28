<p align="center">
  <img src="docs/cover.svg" width="100%" alt="Коробки · Учёт вещей с QR-этикетками">
</p>

<p align="center">
  <a href="https://github.com/BYlbyshik/box-inventory/releases/latest/download/BoxInventory.apk"><b>Скачать для Android</b></a>
  &nbsp; · &nbsp;
  <a href="https://github.com/BYlbyshik/box-inventory/releases/latest/download/BoxInventory-Windows.exe"><b>Скачать для Windows</b></a>
  &nbsp; · &nbsp;
  <a href="https://github.com/BYlbyshik/box-inventory/releases/latest">Все файлы выпуска</a>
</p>

**Где запасной объектив?** Введите «объектив» в поиске и увидите коробку и полку. Уже стоите перед стеллажом? Отсканируйте наклейку телефоном, чтобы открыть список вещей с фотографиями и количеством.

<p align="center">
  <img src="docs/screenshots/android-catalog.png" width="31%" alt="Каталог с поиском, сортировкой и сканером">
  &nbsp;
  <img src="docs/screenshots/android-dark.png" width="31%" alt="Содержимое коробки в тёмной теме">
  &nbsp;
  <img src="docs/screenshots/android-label.png" width="31%" alt="QR-этикетка для печати или экспорта в PDF">
</p>

## Первая коробка

1. Установите [APK для Android 9+](https://github.com/BYlbyshik/box-inventory/releases/latest/download/BoxInventory.apk). Нажмите **＋ Коробка**, укажите название и место хранения. Для работы на одном телефоне можно обойтись без аккаунта.
2. Откройте коробку, нажмите **Добавить предмет** и укажите количество. По желанию сделайте снимок или выберите фото из галереи.
3. Откройте **QR-этикетка**. Сохраните PDF или распечатайте наклейку. Кнопка **Сканер QR** на главном экране откроет карточку по коду.
4. Используйте **＋** и **−** рядом с предметом, чтобы пополнять запасы и отмечать, сколько взяли. Нажмите на миниатюру, чтобы увеличить фото.

**Одна наклейка на весь срок службы коробки.** В QR записан постоянный ID. Список вещей и фотографии хранятся в базе и могут меняться. Для сканирования на другом телефоне подключите его к той же базе.

## Общий каталог

| Режим | Как подключить устройства | На Android | На Windows |
| --- | --- | --- | --- |
| **Локальная сеть (Mesh)** | Одна сеть и общая фраза | Редактирование | Редактирование и печать |
| **Google Диск** | Один аккаунт Google и общий проект OAuth | Редактирование | Просмотр и печать |
| **ONLYOFFICE DocSpace** | API-ключ и папка на портале | Редактирование | Просмотр и печать |

В [DocSpace](docs/sync.md#onlyoffice-docspace) введите адрес портала и API-ключ. По умолчанию программа создаст папку **Коробки** в «Моих документах». Можно указать вложенный путь или ID уже существующей папки.

Для работы в локальной сети на Android откройте **Настройки → Синхронизация → Локальная сеть (Mesh)**. На ПК выберите Mesh на стартовом экране. Введите одинаковую фразу и оставьте приложения открытыми. Телефоны обмениваются записями напрямую, поэтому компьютер можно выключить.

> [!NOTE]
> При первом подключении Mesh телефон добавит текущие коробки в группу. Другая фраза открывает отдельный каталог. Перед сменой облачного аккаунта ознакомьтесь с [правилами объединения данных](docs/sync.md).

[Настроить Mesh, Google Диск или DocSpace →](docs/sync.md)

## Windows и печать этикеток

Запустите [EXE для Windows 10/11 x64](https://github.com/BYlbyshik/box-inventory/releases/latest/download/BoxInventory-Windows.exe). Среда .NET включена в файл. Выберите хранилище, затем найдите нужную коробку по названию, месту, предмету или ID. В строку поиска можно вставить и полный текст QR-кода.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/windows-dark.png">
  <img src="docs/screenshots/windows-light.png" alt="Каталог Windows, содержимое выбранной коробки, фотография и печать">
</picture>

[Светлая тема](docs/screenshots/windows-light.png) · [Тёмная тема](docs/screenshots/windows-dark.png) · [Подключение базы](docs/screenshots/storage.png)

В карточке выберите **Печать этикетки**. Доступны размеры **40 × 30**, **58 × 40**, **58 × 60** и **100 × 150 мм**, а также ручной ввод. Проверьте предпросмотр и нажмите **Выбрать принтер…**. В драйвере этикеточного принтера укажите тот же формат и масштаб 100%.

<p align="center"><img src="docs/screenshots/label.png" width="470" alt="Предпросмотр этикетки размером 58 на 40 миллиметров"></p>

<details>
<summary><b>Горячие клавиши Windows</b></summary>

| Клавиши | Действие |
| --- | --- |
| `Ctrl + F` / `Esc` | Перейти к поиску / очистить запрос |
| `Ctrl + P` | Открыть предпросмотр этикетки |
| `F5` | Обновить каталог |
| `Ctrl + N` | Создать коробку в Mesh |
| `Ctrl + Shift + N` | Добавить предмет в Mesh |
| `F2` | Изменить выбранную коробку или предмет в Mesh |
| `Пробел` | Увеличить фотографию выбранного предмета |

</details>

## Для разработчиков

Android написан на Java, Windows — на C# и WinForms. [Сборка и тесты](docs/build.md) · [Сторонние библиотеки](docs/build.md#сторонние-библиотеки) · [Сообщить об ошибке](https://github.com/BYlbyshik/box-inventory/issues)

В описании ошибки укажите платформу, версию и шаги для воспроизведения. Перед отправкой скриншотов скройте личные данные. Оставьте фразы Mesh, токены и архивы базы на своём устройстве.


---

## 🥔 [Бульба · каталог приложений](https://github.com/BYlbyshik/Bulba-Launcher)

**[Скачать для Windows](https://github.com/BYlbyshik/Bulba-Launcher/releases/latest/download/Bulba-Launcher.exe) · [Скачать для Android](https://github.com/BYlbyshik/Bulba-Launcher/releases/latest/download/Bulba-Launcher.apk)**

Устанавливайте и обновляйте приложения BYlbyshik из одного каталога. Отдельные загрузки по-прежнему доступны в релизах этого проекта.
