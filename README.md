# RedisCacheDemo

[![CI](https://github.com/Anilduz/Redis-In-Memory-Repository-Web/actions/workflows/ci.yml/badge.svg)](https://github.com/Anilduz/Redis-In-Memory-Repository-Web/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)
![Redis](https://img.shields.io/badge/Redis-DC382D?logo=redis&logoColor=white)
![OpenTelemetry](https://img.shields.io/badge/OpenTelemetry-425CC7?logo=opentelemetry&logoColor=white)

Three ways to cache the same ASP.NET Core endpoint with Redis, side by side, with tests that
prove what each one does under concurrency and across several instances:

| Route | Strategy | Built on |
|---|---|---|
| `GET /aside/products/{id}` | Cache-aside | `IDistributedCache` + Redis |
| `GET /hybrid/products/{id}` | Two-level cache | `HybridCache` (in-process L1, Redis L2) |
| `GET /output/products/{id}` | Response cache | Output caching with the Redis store |

🇹🇷 [Türkçe açıklama](#türkçe)

Products are stored in SQLite through EF Core, with an extra 200 ms per read so a miss is easy to see.

```bash
docker compose up -d
dotnet run --project src/RedisCacheDemo --urls http://localhost:5000
```

```text
GET /aside/products/1    →  {"product":{...},"strategy":"aside","source":"database","elapsedMs":203.4}
GET /aside/products/1    →  {"product":{...},"strategy":"aside","source":"cache","elapsedMs":0.73}
GET /hybrid/products/1   →  {"product":{...},"strategy":"hybrid","source":"cache","elapsedMs":0.026}
GET /output/products/1   →  X-Cache: HIT
```

## Architecture

```mermaid
flowchart LR
    C[Client] --> LB{{Load balancer}}

    subgraph A[Instance A]
        A_OUT[Output cache middleware] --> A_EP[Endpoints]
        A_EP --> A_ASIDE[Cache-aside service]
        A_EP --> A_HYB[HybridCache<br/>L1 memory]
    end

    subgraph B[Instance B]
        B_OUT[Output cache middleware] --> B_EP[Endpoints]
        B_EP --> B_HYB[HybridCache<br/>L1 memory]
    end

    LB --> A_OUT
    LB --> B_OUT

    A_ASIDE -- "aside:product:{id}" --> R[(Redis)]
    A_HYB -- "L2 hybrid:product:{id}" --> R
    B_HYB -- L2 --> R
    A_OUT -- "output:* + tags" --> R
    B_OUT --> R
    R -. "pub/sub: invalidate product:{id}" .-> A_HYB
    R -. "pub/sub: invalidate product:{id}" .-> B_HYB

    A_EP -- miss --> DB[(SQLite<br/>EF Core)]
    B_EP -- miss --> DB
```

What happens on a write (`PUT /products/{id}`):

```mermaid
sequenceDiagram
    participant C as Client
    participant A as Instance A
    participant DB as SQLite
    participant R as Redis
    participant B as Instance B
    C->>A: PUT /products/4
    A->>DB: UPDATE products
    A->>R: DEL aside:product:4
    A->>R: HybridCache RemoveByTag product:4 (L1 + L2)
    A->>R: Output cache EvictByTag product:4
    A->>R: PUBLISH invalidate "A|product:4"
    R-->>B: message
    B->>B: HybridCache RemoveByTag product:4 (drops its L1 copy)
    A-->>C: 204
```

Without that last step, instance B keeps answering from its own memory until its L1 entry expires
(five minutes by default). There is a test for both cases.

## Comparing the strategies

| | Cache-aside | HybridCache | Output cache |
|---|---|---|---|
| What is cached | The product (JSON) | The product (object in L1, bytes in L2) | The whole HTTP response |
| Hit path | Redis round trip + deserialize | Process memory, no I/O | Redis round trip, no endpoint code |
| Stampede protection | None, every concurrent miss hits the DB | Yes, one factory call per key | Yes, request locking per key |
| Invalidation | `Remove(key)` | `RemoveByTagAsync`, plus pub/sub for other instances' L1 | `EvictByTagAsync` |
| Missing ids (404) | Not cached | Cached (negative caching) | Not cached (only 200s are stored) |
| Code to write | Most: you own keys, serialization, TTL | One `GetOrCreateAsync` call | One `.CacheOutput("product")` |
| Good fit | Full control, non-HTTP callers | Hot read paths in services | Whole GET responses that are the same for everyone |

## Measured numbers

All from my own machine (4 cores, Redis 7 in Docker, app in Release, 200 ms simulated DB latency),
so read them as relative, not absolute.

**Single request, cold then warm** (`curl`, product 10):

| Strategy | Miss | Warm hit |
|---|---|---|
| Cache-aside | 209 ms | 2.6 ms |
| HybridCache | 204 ms | 0.7 ms |
| Output cache | 234 ms | 1.1 ms |

The time measured inside the app for a warm hit: 0.73 ms for cache-aside (Redis GET + JSON),
0.026 ms for HybridCache (L1).

**Stampede**: `POST /stampede/{strategy}?requests=100` evicts product 1 and fires 100 concurrent reads.

| Strategy | Database reads | Served from cache | Wall time |
|---|---|---|---|
| Cache-aside | **100** | 0 | 270–330 ms |
| HybridCache | **1** | 99 | 205–225 ms |
| Output cache (40 concurrent HTTP requests, in tests) | **1** | 39 | |

**Steady load**: [`load/strategies.js`](load/strategies.js) with k6, 50 virtual users for 15 s,
random ids 1–100 starting from an empty cache.

| Strategy | Requests/s | p50 | p95 | p99 | DB reads |
|---|---|---|---|---|---|
| Cache-aside | 13,743 | 2.81 ms | 6.90 ms | 10.96 ms | 197 |
| HybridCache | 32,776 | 1.13 ms | 3.68 ms | 6.22 ms | 100 |
| Output cache | 23,632 | 1.69 ms | 4.11 ms | 6.59 ms | 100 |

Cache-aside needed 197 database reads to fill 100 keys: the first requests for each id raced each
other. The other two loaded every id exactly once.

## Endpoints

| Method | Route | |
|---|---|---|
| GET | `/aside/products/{id}` | Cache-aside; body says `source: cache` or `database` |
| GET | `/hybrid/products/{id}` | HybridCache; same body |
| GET | `/output/products/{id}` | Output cache; `X-Cache: HIT` / `MISS` header |
| PUT | `/products/{id}` | Update the database, invalidate all strategies and notify other instances |
| DELETE | `/cache/products/{id}` | Evict one product everywhere |
| POST | `/stampede/{aside\|hybrid}?requests=100&productId=1` | Concurrent reads of a cold key; returns DB reads |
| GET | `/stats` | Hits, misses, hit ratio, average time and DB reads per strategy, Redis status |
| POST | `/stats/reset` | Reset `/stats` |
| GET | `/metrics` | Prometheus scrape endpoint (OpenTelemetry) |

See [`RedisCacheDemo.http`](src/RedisCacheDemo/RedisCacheDemo.http).

## Metrics

`CacheMetrics` publishes through `System.Diagnostics.Metrics`, and OpenTelemetry exports it together
with the ASP.NET Core request metrics:

| Instrument | Tags |
|---|---|
| `cache.lookups` (counter) | `strategy`, `result` = `hit` / `miss` |
| `cache.lookup.duration` (histogram, ms) | `strategy`, `result` |
| `cache.database.reads` (counter) | `strategy` |

```bash
curl -s localhost:5000/metrics | grep cache_lookups_total
docker compose --profile monitoring up -d     # Prometheus on http://localhost:9090
```

Set `Telemetry:ConsoleExporter=true` to print the metrics to the console instead.

## Configuration

| Key | Default | |
|---|---|---|
| `ConnectionStrings:redis` | `localhost:6379` | Leave empty to run without Redis (in-memory stores, single instance) |
| `ConnectionStrings:catalog` | `Data Source=catalog.db` | SQLite file, created and seeded with 100 products on startup |
| `Caching:InstanceName` | `redis-cache-demo:` | Prefix for every Redis key and the pub/sub channel |
| `Caching:Expiration` | `00:10:00` | Entry lifetime in Redis |
| `Caching:LocalExpiration` | `00:05:00` | HybridCache L1 lifetime |
| `Caching:PublishInvalidations` | `true` | Broadcast invalidations to other instances |
| `Database:SimulatedLatencyMs` | `200` | Added to every database read |

## Tests

```bash
dotnet test
```

31 tests, all through the real HTTP pipeline (`WebApplicationFactory`):

- **In memory** (no Redis): hits, invalidation on update, per-product tag eviction, negative caching,
  `/stats` and `/metrics`.
- **Stampede**: 40 concurrent reads of a cold key reach the database 40 times with cache-aside,
  once with HybridCache and once with output caching.
- **Real Redis** ([Testcontainers](https://dotnet.testcontainers.org/), needs Docker): two app instances
  sharing one Redis and one SQLite file. Instance B is served from Redis without touching the database,
  output responses are shared, an update on A drops B's L1 copy through pub/sub, and with pub/sub
  turned off B keeps returning the stale value.

Each Redis test uses its own key prefix, so they share a single container.

## Load test

```bash
dotnet run -c Release --project src/RedisCacheDemo --urls http://localhost:5000
k6 run -e STRATEGY=hybrid load/strategies.js
# or without installing k6
docker run --rm -i --network host -e STRATEGY=aside grafana/k6 run - < load/strategies.js
```

## Project layout

```text
src/RedisCacheDemo/
  Program.cs                     wiring: EF Core, Redis, HybridCache, output cache, OpenTelemetry
  Data/                          SQLite catalog and the counted, deliberately slow ProductStore
  Caching/                       one class per strategy, invalidation + pub/sub, output cache tagging
  Endpoints/ProductEndpoints.cs  routes, /stampede and /stats
  CacheMetrics.cs                System.Diagnostics.Metrics instruments
tests/RedisCacheDemo.Tests/      in-memory, stampede and Testcontainers suites
load/                            k6 script and Prometheus config
```

## Türkçe

**RedisCacheDemo**, aynı ASP.NET Core endpoint'ini Redis ile cache'lemenin üç farklı yolunu yan yana gösterir. Her yaklaşımın eşzamanlı istekler altında ve birden fazla instance'ta nasıl davrandığını testlerle kanıtlar.

- `GET /aside/products/{id}`: **Cache-aside**, `IDistributedCache` + Redis.
- `GET /hybrid/products/{id}`: **İki seviyeli cache**, `HybridCache` (process içi L1, Redis L2).
- `GET /output/products/{id}`: **Response cache**, Redis store'lu output caching.

Ürünler EF Core ile SQLite'ta tutulur; cache miss'i kolayca görmek için her okumaya yapay olarak 200 ms eklenir.

### Öne çıkanlar

- **Invalidation**: `PUT /products/{id}` veritabanını günceller, üç stratejinin cache'ini de temizler ve Redis pub/sub ile diğer instance'lara haber verir. Bu son adım olmazsa diğer instance kendi bellekteki (L1) eski kopyasından cevap vermeye devam eder; iki durum için de test var.
- **Stampede karşılaştırması**: `POST /stampede/{strategy}` soğuk bir anahtara 100 eşzamanlı istek atar. Cache-aside'da veritabanına 100 kez gidilirken HybridCache ve output cache'te yalnızca 1 kez gidilir.
- **Ölçümler**: README'deki k6 yük testi ve gecikme sonuçları, farklı stratejileri göreli olarak kıyaslamak içindir (tek makinede ölçüldü).
- **Metrikler**: `cache.lookups`, `cache.lookup.duration`, `cache.database.reads` OpenTelemetry ile dışa aktarılır; `/metrics` üzerinden Prometheus okuyabilir.
- Redis bağlantısı boş bırakılırsa uygulama Redis olmadan (bellek içi store'larla, tek instance) çalışır.

Kısaca: tam kontrol ve HTTP dışı kullanım için cache-aside, sık okunan servis yolları için HybridCache, herkese aynı dönen GET yanıtları için output cache uygun.

### Çalıştırma

```bash
docker compose up -d
dotnet run --project src/RedisCacheDemo --urls http://localhost:5000
```

İstekleri denemek için `src/RedisCacheDemo/RedisCacheDemo.http` dosyasını kullanabilirsiniz. Prometheus'u da açmak için `docker compose --profile monitoring up -d`.

### Testler

```bash
dotnet test
```

31 test gerçek HTTP pipeline'ı (`WebApplicationFactory`) üzerinden koşar: bellek içi senaryolar, stampede testleri ve Testcontainers ile gerçek Redis'i paylaşan iki uygulama instance'ı (Docker gerekir).

### Yük testi

```bash
dotnet run -c Release --project src/RedisCacheDemo --urls http://localhost:5000
k6 run -e STRATEGY=hybrid load/strategies.js
```

## License

MIT
