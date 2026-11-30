# Detailed local status —1.5.7 addition

Separate named pipe `HardwareAgent.Details.v1`: one UTF8 JSON line on connect, no request body, same local-only authenticated-read ACL as summary. schemaVersion1, agentVersion, updatedUtc, stale, truncated, rows (component/kind/parameter/value/status/reason). Max256rows and120000UTF8 bytes. Caller should use connect/read deadlines and131072-byte cap; close after line. Last immutable snapshot only; no raw SMART or credentials; no network port or extra hardware poll. Status values OK/ATTENTION/ALERT/NO_DATA; stale must not be green. Companion ProstoDesk requires password access for remote detailed requests. Existing summary pipe stays unchanged and independently served.

Historical summary documentation follows.

# Local PC status API v1 — Hardware Agent 1.5.3

Призначення: ProstoDesk на цьому ж ПК читає загальний стан запущеного агента. Код ProstoDesk у цьому пакеті не змінено.

- Named pipe: `\\.\pipe\HardwareAgent.Status.v1` (у .NET serverName `.` і pipeName `HardwareAgent.Status.v1`).
- Підключення: `PipeDirection.In`, необов’язково Asynchronous. Після підключення агент сам надсилає ОДИН рядок UTF-8 JSON, без BOM, із LF. Команду/запит надсилати не потрібно. Прочитати ReadLine і закрити з’єднання.
- Лише локальні автентифіковані користувачі мають читання; NETWORK SID має deny. Стандартному локальному користувачу не потрібно запускати ProstoDesk від адміністратора. Windows ACL/рівні доступу потребують фактичного тесту на ПК.
- Сервер не відкриває TCP/HTTP-порт. Контроль вентилятора, скидання подій, налаштування, паролі та ключі через цей канал недоступні.
- Один клієнт за раз, обробка окремим worker, граничний час після підключення. Рекомендований timeout клієнта: 2000мс. За потреби повторити через кілька секунд, не частіше1разу/5с.
- Агент не запущений/pipe недоступний/timeout: у ProstoDesk показувати `UNAVAILABLE` («Агент недоступний»), не підставляти OK. Це локальний стан, він не залежить від підключення до центрального сервера.

Приклад відповіді:

```json
{"schemaVersion":1,"agentVersion":"1.5.3","windowsName":"OFFICE-PC","displayName":"Офіс бухгалтерія","status":"ATTENTION","lastKnownStatus":"ATTENTION","updatedUtc":"2026-10-15T23:15:00Z","generatedUtc":"2026-10-15T23:15:01Z","stale":false,"staleAfterSeconds":60,"counts":{"total":4,"ok":3,"attention":1,"alert":0,"noData":0}}
```

`status`: ALERT має найвищий пріоритет, потім ATTENTION, потім NO_DATA (частина вибраних компонентів недоступна або список порожній), інакше OK — як значок у треї. Враховуються тільки вибрані компоненти/вентилятори і чинні правила агента, зокрема зафіксовані події вентиляторів.

`updatedUtc`: час останнього оцінювання локального знімка, НЕ час кожного фізичного датчика. Застарілі фізичні показники вже враховуються оцінювачем стану. `generatedUtc`: час формування відповіді. `stale`: понад60с без нового оцінювання або недійсний майбутній час. Тоді status=NO_DATA, lastKnownStatus зберігає попередній стан, а counts переносить компоненти у noData. До першого знімка updatedUtc=null і status=NO_DATA.

`counts`: кількість компонентів/датчиків, не кількість фізичних пристроїв. Клієнт має перевіряти schemaVersion і обробляти невідомі значення status як NO_DATA; додаткові поля ігнорувати.

## Читання та Windows smoke test

Запустіть агент, потім у PowerShell з папки Portable:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Read-PC-Status.ps1
```

Звірте status зі значком агента. Повторіть кілька разів, згорніть агент у трей й повторіть. Протестуйте читання зі звичайного користувача, коли агент працює від адміністратора. Після виходу з агента читання повинно завершитися помилкою/timeout, а не повернути старе OK.

Для майбутнього ProstoDesk скопіюйте `Integration/HardwareAgentStatusClient.cs` у його проєкт (.NET Framework4.8). Викликайте `await HardwareAgentStatusClient.ReadJsonAsync()`; розберіть JSON через наявний JSON-парсер. Не блокуйте UI потік.

Технічна основа: https://learn.microsoft.com/windows/win32/ipc/named-pipes — для локального каналу Microsoft рекомендує заборонити NETWORK SID.

Автотести пакета перевіряють агрегацію, пріоритет, час, формат, відсутність секретів та незмінність кешу. Нативний Named Pipe/Windows ACL у Linux-середовищі збірки не виконувалися.