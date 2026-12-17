# Подготовка к защите лабораторной работы № 9

## Краткая формулировка проекта

Проект **FlowerDeliveryDistributedSystem** состоит из .NET 8 сервера,
.NET 8 консольного клиента и PostgreSQL 16. Сервер принимает JSON-запросы
по TCP-порту 5000, обрабатывает операции предметной области и работает с
базой данных.

Лабораторная № 9 демонстрирует развертывание серверного приложения в
локальном Kubernetes-кластере с масштабированием, Service, ConfigMap,
журналами, диагностикой и восстановлением.

---

## 1. Архитектура развертывания

```text
docker run/local image flower-server:1.0
                 |
                 v
Kubernetes Deployment flower-server
                 |
                 +---- Pod flower-server-... (сервер)
                 +---- Pod flower-server-... (сервер)
                 +---- Pod flower-server-... (сервер)
                 |
                 v
Kubernetes Service flower-server:5000
                 ^
                 |
kubectl port-forward / локальный клиент
                 |
                 v
Kubernetes Service flower-postgres:5432
                 |
                 v
PostgreSQL 16
```

В Docker Compose PostgreSQL доступен на хосте как `localhost:5433`,
а внутри Compose-сети сервер подключается к имени `postgres:5432`.
В Kubernetes сервер подключается к `flower-postgres:5432`.

---

## 2. Docker-образ сервера

Сервер собран многоэтапным Dockerfile:

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY ["Server/Server.csproj", "Server/"]
RUN dotnet restore "Server/Server.csproj"

COPY . .
RUN dotnet publish "Server/Server.csproj" \
    --configuration Release \
    --output /app/publish \
    --no-restore \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENV FLOWER_DELIVERY_SERVER_PORT=5000
EXPOSE 5000
ENTRYPOINT ["dotnet", "Server.dll"]
```

Команда сборки:

```powershell
docker build -t flower-server:1.0 -f Server/Dockerfile .
```

Результат:

```text
flower-server:1.0 df016f41694a
```

Используется локальный образ сервера с именем
`flower-server:1.0`. В Deployment политика загрузки
`imagePullPolicy: IfNotPresent` позволяет Kubernetes использовать образ
из локального Docker image store, если он уже присутствует.

---

## 3. Локальная среда Kubernetes

Использован локальный Kubernetes-кластер Docker Desktop:

```text
https://127.0.0.1:61193
Контекст kubectl: локальный Docker Desktop Kubernetes
Узел: desktop-control-plane
Роль: control-plane
```

Проверочная команда:

```powershell
kubectl cluster-info
kubectl get nodes
```

---

## 4. Результат проверки кластера и узлов

```text
Kubernetes control plane is running at https://127.0.0.1:61193
CoreDNS is running at https://127.0.0.1:61193/api/v1/namespaces/kube-system

NAME                    STATUS   ROLES           AGE   VERSION
desktop-control-plane   Ready    control-plane   62m   v1.36.1
```

Кластер доступен, один управляющий узел готов принимать рабочие нагрузки.

---

## 5. Содержимое deployment.yaml

Полный содержательный фрагмент сервера:

```yaml
apiVersion: apps/v1
kind: Deployment
metadata:
  name: flower-server
  labels:
    app: flower-server
spec:
  replicas: 1
  selector:
    matchLabels:
      app: flower-server
  template:
    metadata:
      labels:
        app: flower-server
    spec:
      containers:
      - name: server
        image: flower-server:1.0
        imagePullPolicy: IfNotPresent
        ports:
        - containerPort: 5000
        env:
        - name: FLOWER_DELIVERY_SERVER_PORT
          value: "5000"
        - name: FLOWER_DELIVERY_CONNECTION_STRING
          value: "Host=flower-postgres;Port=5432;Database=flower_delivery;Username=flower;Password=flower"
        - name: APP_MODE
          valueFrom:
            configMapKeyRef:
              name: flower-server-config
              key: APP_MODE
```

Полный файл находится в [k8s/deployment.yaml](
/d:/bstu/riot/FlowerDeliveryDistributedSystem/k8s/deployment.yaml).

---

## 6. Назначение replicas, меток и селекторов

- `replicas: 1` задает начальное желаемое количество экземпляров.
- `metadata.labels.app: flower-server` помечает Deployment.
- `spec.selector.matchLabels.app: flower-server` сообщает Deployment,
  какие Pod он должен контролировать.
- `template.metadata.labels.app: flower-server` задает метку создаваемым Pod.
- Метки совпадают с метками Service, поэтому Service автоматически
  выбирает нужные Pod.

В ходе защиты выполнялось масштабирование с 1 до 2 и затем до 3 реплик.
Результат финального состояния:

```text
replicas=3, ready=3, available=3
```

---

## 7. Процесс развертывания Deployment

Команды:

```powershell
kubectl apply --dry-run=client -f k8s/deployment.yaml
kubectl apply -f k8s/deployment.yaml
kubectl apply -f k8s/service.yaml
kubectl apply -f k8s/configmap.yaml
kubectl apply -f k8s/postgres-deployment.yaml
kubectl apply -f k8s/postgres-service.yaml
```

Процесс:

1. Kubernetes читает Deployment.
2. Deployment создается через ReplicaSet.
3. ReplicaSet создает требуемое количество Pod.
4. Scheduler размещает Pod на узле.
5. kubelet запускает контейнер образа `flower-server:1.0`.
6. Контейнер читает переменные окружения и подключается к PostgreSQL.
7. Сервер начинает слушать TCP-порт 5000.

Проверка синтаксиса манифестов успешна:

```text
deployment.apps/flower-server configured (dry run)
service/flower-server unchanged (dry run)
configmap/flower-server-config unchanged (dry run)
```

---

## 8. Состояние Pod после развертывания

```text
NAME                            READY   STATUS    RESTARTS   AGE
flower-server-bfd6d8549-hnwhm   1/1     Running   0          3m
flower-server-bfd6d8549-xlbfs   1/1     Running   0          44m
flower-server-bfd6d8549-zvjkr   1/1     Running   0          3m
```

Параметры контейнера:

```text
Image: flower-server:1.0
ContainerPort: 5000
Status: Running
Ready: 1/1
```

---

## 9. Содержимое service.yaml

```yaml
apiVersion: v1
kind: Service
metadata:
  name: flower-server
  labels:
    app: flower-server
spec:
  type: ClusterIP
  selector:
    app: flower-server
  ports:
  - port: 5000
    targetPort: 5000
    protocol: TCP
```

Полный файл находится в [k8s/service.yaml](
/d:/bstu/riot/FlowerDeliveryDistributedSystem/k8s/service.yaml).

---

## 10. Назначение Service

`Service` предоставляет стабильную внутреннюю точку доступа к Pod.

- тип `ClusterIP` доступен только внутри Kubernetes-кластера;
- `port: 5000` — порт самого Service;
- `targetPort: 5000` — порт контейнера;
- `selector.app: flower-server` выбирает Pod серверного приложения;
- Kubernetes распределяет TCP-соединения между доступными Pod.

Результат:

```text
service/flower-server ClusterIP 10.96.196.215 5000/TCP
```

---

## 11. Соответствие портов и меток

```text
Deployment Pod label: app=flower-server
Service selector:     app=flower-server

Service port:         5000
Container port:       5000
Target port:          5000

PostgreSQL Service:   flower-postgres:5432
PostgreSQL container: 5432
```

Соответствие меток позволяет Service находить серверные Pod.
Соответствие портов направляет соединение к серверному TCP-сокету.

---

## 12. Способ доступа клиента к серверу

Из-за `ClusterIP` нет прямого опубликованного порта из Kubernetes наружу.
Для демонстрации используется port-forward:

```powershell
kubectl port-forward service/flower-server 5000:5000
```

Результат:

```text
Forwarding from 127.0.0.1:5000 -> 5000
Forwarding from [::1]:5000 -> 5000
```

Клиент локально подключается к `127.0.0.1:5000`.
Kubernetes перенаправляет соединение к одному из реплик Service.

---

## 13. Основные операции предметной области

Через TCP и JSON проверены три операции:

### CreateOrder

```json
{
  "operation": "CreateOrder",
  "data": {
    "customerName": "K8s-тест",
    "bouquetName": "Ромашки",
    "deliveryAddress": "ул. Тестовая 9",
    "scheduledAt": "2026-12-17 10:00"
  }
}
```

Результат:

```json
{
  "success": true,
  "event": "OrderCreated",
  "data": {
    "orderId": "3",
    "customer": "K8s-тест",
    "bouquet": "Ромашки",
    "status": "Created"
  },
  "instance": "Primary"
}
```

### GetStock

```json
{
  "success": true,
  "event": "StockListed",
  "data": {
    "bouquet": "Ромашки",
    "available": 1,
    "inventory": [
      {
        "bouquetName": "Ромашки",
        "available": 1
      }
    ]
  },
  "instance": "Primary"
}
```

### GetOrders

Результат содержит заказы из базы данных со статусом `Created`.

Все три операции завершились с `success=true`.

---

## 14. Масштабирование вверх и вниз

Уменьшение до двух реплик:

```powershell
kubectl scale deployment flower-server --replicas=2
kubectl rollout status deployment/flower-server
kubectl get deployment flower-server
```

Результат:

```text
deployment.apps/flower-server scaled
flower-server   2/2   2   2
```

Увеличение до трех реплик:

```powershell
kubectl scale deployment flower-server --replicas=3
kubectl rollout status deployment/flower-server
```

Результат:

```text
Waiting for deployment rollout to finish...
deployment "flower-server" successfully rolled out
flower-server   3/3   3   3
```

---

## 15. Эксперимент с удалением Pod

Удален один из рабочих Pod:

```powershell
$pod=(kubectl get pods -l app=flower-server -o jsonpath='{.items[0].metadata.name}')
kubectl delete pod $pod
kubectl rollout status deployment/flower-server --timeout=60s
kubectl get pods -l app=flower-server
```

Удаленный экземпляр был заменен автоматически.

---

## 16. Восстановление заданного количества экземпляров

После удаления Pod Kubernetes создал новый Pod.
Deployment снова получил желаемое состояние `3 реплики`.

```text
flower-server-bfd6d8549-ghdhh   1/1 Running
flower-server-bfd6d8549-jqz59   1/1 Running
flower-server-bfd6d8549-xlbfs   1/1 Running
```

События подтверждают:

```text
Deleted pod: flower-server-bfd6d8549-94n4f
Created pod: flower-server-bfd6d8549-ghdhh
deployment successfully rolled out
```

Это демонстрирует свойство ReplicaSet поддерживать заданное количество Pod.

---

## 17. Содержимое ConfigMap

```yaml
apiVersion: v1
kind: ConfigMap
metadata:
  name: flower-server-config
data:
  APP_MODE: "kubernetes"
```

Полный файл находится в [k8s/configmap.yaml](
/d:/bstu/riot/FlowerDeliveryDistributedSystem/k8s/configmap.yaml).

---

## 18. Передача параметра через переменную окружения

В Deployment переменная передается из ConfigMap:

```yaml
- name: APP_MODE
  valueFrom:
    configMapKeyRef:
      name: flower-server-config
      key: APP_MODE
```

В серверном коде переменная читается при старте:

```csharp
string? appMode =
    Environment.GetEnvironmentVariable("APP_MODE");

Console.WriteLine($"APP_MODE: {appMode ?? "не указан"}");
```

Пересборка образа для изменения значения ConfigMap не требуется.

---

## 19. Результат использования параметра приложением

Журналы запуска серверного Pod:

```text
APP_MODE: kubernetes
сервер системы заказа и доставки цветов
для остановки нажмите Ctrl+C
сервер запущен на порту 5000
```

Таким образом, приложение действительно получает конфигурацию
из Kubernetes ConfigMap.

---

## 20. Намеренно созданная ошибка конфигурации

Временно изменен образ Deployment:

```yaml
image: flower-server:wrong-tag
```

После применения манифеста Pod получил ошибку:

```text
STATUS: ErrImagePull
STATUS: ImagePullBackOff
IMAGE: flower-server:wrong-tag
```

---

## 21. Диагностика ошибки и способ исправления

Команда диагностики:

```powershell
kubectl get pods -l app=flower-server
kubectl describe pod <pod-name>
kubectl get events --sort-by=.lastTimestamp
```

Причина ошибки:

```text
Failed to pull image "docker.io/library/flower-server:wrong-tag":
repository does not exist or may require authorization
Error: ErrImagePull
Back-off pulling image "flower-server:wrong-tag"
```

Исправление:

```yaml
image: flower-server:1.0
```

После повторного apply Kubernetes снова использовал локальный образ:

```text
Pulled image "flower-server:1.0"
Container created
Container started
flower-server   3/3   3   3
```

---

## 22. Журналы и события Kubernetes

Журналы сервера:

```powershell
kubectl logs deployment/flower-server --tail=20
```

Результат:

```text
APP_MODE: kubernetes
сервер системы заказа и доставки цветов
для остановки нажмите Ctrl+C
сервер запущен на порту 5000
```

События Kubernetes:

```text
Scaled up replica set flower-server-bfd6d8549 from 1 to 3
Created pod: flower-server-bfd6d8549-hnwhm
Created pod: flower-server-bfd6d8549-zvjkr
Container image "flower-server:1.0" already present on machine
Container started
```

События намеренной ошибки:

```text
Failed to pull image "flower-server:wrong-tag"
ErrImagePull
ImagePullBackOff
Deleted pod: flower-server-548cf5b84d-nclr7
Scaled up replica set flower-server-bfd6d8549 from 1 to 3
```

---

## 23. Unit-тестирование

Команда запуска:

```powershell
$env:FLOWER_DELIVERY_CONNECTION_STRING =
  "Host=localhost;Port=5433;Database=flower_delivery;Username=flower;Password=flower"

dotnet test Tests\Tests.csproj --configuration Release --verbosity minimal
```

Итог:

```text
Пройден! не пройдено 0, пройдено 15, пропущено 0, всего 15
```

Тесты покрывают, в частности:

- разбор корректных и некорректных JSON-запросов;
- структурированные ошибки;
- недоступный сервер;
- недоступную базу данных;
- валидацию Compose;
- выполнение 100 параллельных чтений;
- репликацию и переключение Primary/Replica;
- Pub/Sub;
- выбор лидера и консенсус пяти узлов.

Compose PostgreSQL при этом опубликован на хосте как `5433:5432`,
поэтому строка тестового подключения использует порт 5433.

---

## 24. Сравнение Docker и Kubernetes

| Характеристика | Docker / Compose | Kubernetes |
|---|---|---|
| Запуск контейнеров | Команда compose up | Deployment |
| Реплики | Требует ручной настройки | replicas и ReplicaSet |
| Стабильный адрес | DNS Compose-сети | Service ClusterIP |
| Масштабирование | Ограничено Compose | kubectl scale |
| Восстановление Pod | Перезапуск контейнера | Автоматическое создание замены |
| Конфигурация | Environment в Compose | ConfigMap и Secrets |
| Подход к сети | Docker bridge/network | Kubernetes CNI и DNS |
| Балансировка | Обычно отдельными средствами | Service распределяет запросы |
| Постоянные данные | Named volume | PersistentVolume в производстве |

Docker отвечает за сборку и упаковку приложения в образ.
Kubernetes отвечает за размещение, масштабирование, доступ и восстановление
контейнеров. Docker Compose удобен для локального запуска всего набора
сервисов, а Kubernetes лучше подходит для управления распределенным приложением
с несколькими экземплярами.

---

## Короткие формулировки для устного ответа

1. **Docker-образ:** `flower-server:1.0`, собран из .NET 8 Server/Dockerfile.
2. **Среда:** локальный Kubernetes Docker Desktop, control-plane
   `desktop-control-plane`, адрес API `127.0.0.1:61193`.
3. **Deployment:** управляет серверными Pod, использует image
   `flower-server:1.0`, порт 5000 и переменные PostgreSQL/APP_MODE.
4. **replicas:** желаемое число Pod, ReplicaSet восстанавливает потерянные.
5. **labels/selectors:** связывают Deployment, Pod и Service.
6. **Service:** дает стабильный адрес `flower-server:5000` внутри кластера.
7. **Доступ:** `kubectl port-forward` с локального порта 5000.
8. **Масштабирование:** проверено увеличение до 3 и уменьшение до 2.
9. **Удаление Pod:** новый Pod создался автоматически.
10. **ConfigMap:** передает `APP_MODE=kubernetes` как переменную окружения.
11. **Ошибочный образ:** вызвал `ErrImagePull` и `ImagePullBackOff`;
    исправление — верный образ `flower-server:1.0`.
12. **Тесты:** 15 из 15 пройдены.
