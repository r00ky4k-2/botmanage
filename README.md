# Crystal Lab Windows Steam Manager

Локальное WPF-приложение для Windows 10/11, .NET 8. Оно подключается к Steam через QR, читает инвентарь CS2, показывает цены Steam в рублях и позволяет подготовить выбранные предметы к публикации в склад Crystal Lab.

## Реализовано в текущей ветке

- QR-вход через SteamKit2 и отдельная SteamClient-сессия.
- Refresh token хранится локально под Windows DPAPI CurrentUser.
- Получение web access token и cookie steamLoginSecure для чтения приватного инвентаря.
- Чтение CS2 inventory (appid 730, context 2) с пагинацией.
- Цена Steam в RUB; исходная цена сайта — округление 1:1 в кристаллы.
- Ручная корректировка цены каждой карточки.
- Выбор карточек, «Выбрать все» только для предметов с ценой и определённым износом, «Снять выбор».
- Публикация выбранных предметов отдельным запросом POST /api/shop/bot-import-selected. Полный snapshot endpoint bot-sync не вызывается.
- Секрет Worker сохраняется в локальном DPAPI-хранилище.

## Ограничения текущего потока

- Steam-аккаунт, выбранный в приложении, должен совпадать с ID склада, указанным в SHOP_BOT_STEAM_IDS.
- Backend принимает только 1–100 выбранных предметов за запрос.
- Публикация создаёт/обновляет записи складского каталога. Она НЕ отправляет Steam Trade Offer и не перемещает скины между Steam-аккаунтами.
- Инвентарь может содержать предметы без износа (кейсы, наклейки и т. п.); они остаются видимыми, но не доступны для публикации этим skin-потоком.
- Для предметов, которым Steam не вернул цену, публикация заблокирована до получения цены.
- Steam Community/Market может ограничивать запросы; успешная сборка не гарантирует, что Steam разрешит чтение инвентаря в любой момент.

## Подготовка backend

1. Применить backend/migrations/0006_shop_manual_prices.sql к D1.
2. Установить Worker secrets/vars:
   - SHOP_BOT_SYNC_SECRET — длинный случайный секрет;
   - SHOP_BOT_STEAM_IDS — разрешённые SteamID64 складских аккаунтов через запятую.
3. Развернуть backend с маршрутом /api/shop/bot-import-selected.

Не помещайте Steam refresh token, cookies или SHOP_BOT_SYNC_SECRET в Git. Секрет вводится локально в приложении; DPAPI шифрует его для текущего Windows-пользователя.

## Проверка CI

GitHub Actions выполняет Release-сборку WPF-проекта на Windows при изменениях в этой папке.

## Сборка и запуск

На Windows с .NET 8 SDK:

```powershell
dotnet restore .\apps\windows-steam-manager\CrystalLab.SteamManager\CrystalLab.SteamManager.csproj
dotnet build .\apps\windows-steam-manager\CrystalLab.SteamManager\CrystalLab.SteamManager.csproj --configuration Release
dotnet run --project .\apps\windows-steam-manager\CrystalLab.SteamManager\CrystalLab.SteamManager.csproj
```

После сборки выполните QR-вход тестовым аккаунтом, проверьте чтение инвентаря и только затем пробуйте публикацию на тестовом складе. Не используйте основной склад до проверки цен, статусов обмена и API-ответа.