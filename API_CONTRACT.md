# Hardware Agent API v1

Адреса задається агенту, наприклад `http://192.168.0.90:8080`. Запити ініціює тільки агент. UTF-8 JSON, UTC ISO 8601. Чинний сервер і Telegram-бот оновлюються з пакета ServerPatch; `tools/dev_server.py` — робочий референсний приймач для інтеграції.

## Перевірка зв’язку

`GET /api/v1/health` → HTTP 200 `{"schemaVersion":1}`. Не реєструє клієнта.

## Реєстрація

`POST /api/v1/agents/register`

```json
{"schemaVersion":1,"clientId":"persistent-guid","displayName":"Каса 2","windowsName":"WIN-KASA2","agentVersion":"1.5.0","registrationPassword":"Мій пароль для ПК! 2026"}
```

`registrationPassword` у UTF-8 JSON при реєстрації; після неї `Authorization: Bearer <client key>` використовується автоматично. Пароль не передається як Bearer. Сервер повертає той самий клієнт за ClientId, оновлює ім’я без дублювання, призначає стан «новий» для майбутнього бота. Агент не призначає групу.

```json
{"clientKey":"issued-secret","policy":{"revision":"pc-42-v1","thresholds":{"cpu/temperature":{"warning":78,"critical":92,"holdSeconds":60,"hysteresis":2},"gpu/temperature":{"warning":80,"critical":90,"holdSeconds":60,"hysteresis":2}}}}
```

Без `policy` агент продовжує використовувати останні кешовані правила. Порожній `thresholds` застосовує локальні стандартні межі. Валідна політика записується на диск до застосування.

## Телеметрія

`POST /api/v1/agents/telemetry` із `Authorization: Bearer <client key>`.

```json
{
 "schemaVersion":1,"agentVersion":"1.5.0","eventId":"unique-guid","clientId":"persistent-guid",
 "displayName":"Каса 2","windowsName":"WIN-KASA2","observedUtc":"2026-10-14T00:00:00Z",
 "policyRevision":"pc-42-v1","droppedSamples":0,
 "components":[{"id":"sensor:/intelcpu/0","name":"Intel CPU","kind":"cpu","serial":null,
 "metrics":[{"id":"/intelcpu/0/temperature/0","name":"CPU Package","unit":"°C","value":54,
 "observedUtc":"2026-10-14T00:00:00Z","state":1,"reason":"У межах правил"}]}]
}
```

Стани числові: 0 NoData, 1 OK, 2 Attention, 3 Fail. `value:null` означає відсутні дані; не нуль. Сервер зберігає `observedUtc` метрики окремо від часу отримання.

Відповідь після надійного збереження:

```json
{"acceptedEventId":"unique-guid","policy":{"revision":"pc-42-v1","thresholds":{}}}
```

Повторний EventId ідемпотентний. Якщо відповідь загубилася, агент надішле той самий EventId знову. Черга видаляється тільки після збігу acceptedEventId. Старі відкладені знімки не повинні знижувати last_seen або запускати Telegram-сповіщення як поточні події.

Реєстрація повторюється раз на годину, після зміни імені/налаштувань або помилки зв’язку. Правила можна повернути з будь-якої відповіді. Агент не має вхідного HTTP-сервера.

## Індивідуальні пороги

Пріоритет: `component.id + "/" + metric.id` → `kind + "/temperature"` → локальні стандартні пороги. Для зносу: точний ID → `disk/wear_used_percent` → локальні межі 40/80 зі строгим порівнянням > для зносу.

Для прикладу вище точний ключ: `sensor:/intelcpu/0//intelcpu/0/temperature/0` (подвійний `/` допустимий, це буквально конкатенація ID).

Сервер зберігає пороги окремо для кожного ClientId. Групи, індивідуальні ім’я/пороги через бот, сповіщення/відновлення/антиспам — майбутня серверна частина.

## Референсний Debian-приймач

Python 3.9+, сторонні пакети не потрібні:

```bash
export HARDWARE_AGENT_REGISTRATION_PASSWORD='Мій пароль для ПК! 2026'
python3 tools/dev_server.py --host 0.0.0.0 --port 8080 --db agent-dev.sqlite --policies policies.json
```

Агенту задати `http://IP-DEBIAN:8080` та той самий пароль. Видається персональний clientKey; заявки/знімки зберігаються в SQLite. Це інтеграційний приймач, без Telegram, системного сервісу та промислового керування користувачами.

`policies.json` — об’єкт ClientId → policy; файл можна редагувати без перезапуску приймача. Відсутня політика повертає локальні стандартні пороги.

```json
{"persistent-guid":{"revision":"pc-42-v2","thresholds":{"cpu/temperature":{"warning":75,"critical":90,"holdSeconds":60,"hysteresis":2}}}}
```

Тести приймача:

```bash
python3 -m unittest discover -s Tests -p 'test_*.py'
```

## SMART-звіт у телеметрії (1.2.1)

Кожен диск додатково має `smart`: `healthPercent` (залишковий ресурс 0–100 або null), `healthBasis` (джерело/пояснення), `attributes` (всі отримані ATA VALUE/WORST/THRESH/RAW), `raw` (повний JSON smartctl -x). Сервер зберігає це без втрат; Telegram-бот відкриватиме його за вибраним диском. Відсоток не заміняє critical warning / статус SMART / лічильники помилок.

З CPU/GPU/плат надсилаються лише температури, плюс один CPU Total. Перелік температурних датчиків збережений для індивідуальних серверних правил; вікно агента показує максимальну температуру компонента.

## Агент 1.5.0: HWiNFO Shared Memory

Сервер1.2.0/schema1 без змін. `fan:hwinfo:<sensorID hex>:<instance hex>:<readingID hex>` має kind=board, metric=fan_rpm/unit=RPM і наявний fan object. Температури мають ID `hwinfo:temp:<...>`, kind cpu/gpu/board, metric=temperature/unit=°C. Невалідні/застарілі значення передаються як null із unavailableReason. Прикладні назви локалізовані, ідентичність числова; індекс рядка/назва не є ключем. Температури обираються окремо, автоматична заміна LHM не відбувається. Нові налаштування UseHwInfo, StartHwInfoWithAgent та HwInfoExecutable залишаються локальними і не додаються до телеметрії; пароль/ключ Windows не передається й не зберігається.

Довідка про інтерфейс: https://www.hwinfo.com/forum/threads/shared-memory-support.18/ та https://www.hwinfo.com/forum/threads/shared-memory-interface-v2-extension-to-support-utf-8-strings.8462/ . Парсер є власною реалізацією читання; SDK/заголовки або бінарні файли HWiNFO не розповсюджуються в пакеті.

## Агент 1.4.1: HP WMI

Протокол не змінюється: `schemaVersion=1`, сервер 1.2.0 сумісний. HP-вентилятор має ID `fan:hp-wmi:<sha256 InstanceName>`, `kind=board`, metric `fan_rpm`, `unit=RPM` та існуючий об'єкт `fan`. Інформація про відсутній/неактивний/недійсний датчик передається через `value=null` і `unavailableReason`. Немає нових значень kind чи обов'язкових серверних полів. Вибір одного з двох альтернативних класів HP не змінює ID. Співвідношення різних провайдерів LHM/HP не вгадується за однаковими RPM чи іменами; користувач обирає потрібне джерело у налаштуваннях вентиляторів.

## Доповнення 1.4.0 / Server1.2.0
Компонент вентилятора має kind=board, id=fan:<sensor-id>, fan={cpuCooling:boolean,criticalAfterSeconds:60..604800,resetToken:string}, одну метрику fan_rpm з unit=RPM. Відсутній value — null. Невибрані вентилятори не передаються. resetToken змінюється при ручному скиданні: сервер починає нову історію зафіксованої події цього вентилятора. kind=fan не вводиться.
Відповіді register/telemetry можуть містити resetFanEventsToken (не секрет). Агент застосовує новий токен один раз, скидає події вентиляторів і зберігає факт виконання між перезапусками. Повтор відповіді з тим самим токеном не скидає нові події.
POST /api/v1/ui/pc/{cid}/reset-fans вимагає bot-serviceBearer та X-Telegram-Id чинного адміністратора. Команда надходить агенту вихідним каналом; вхідний порт на ПК не потрібний.
SMARTдублі в старій черзі усуваються без зміни EventId. Репорти альтернативних шляхів — smart.alternateRawReports. Якщо fan відсутній/alternateRawReports порожній, ці нові властивості не серіалізуються, щоб не змінювати байтовий зміст старих валідних подій при повторі.