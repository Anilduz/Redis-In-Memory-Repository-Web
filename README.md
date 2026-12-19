# RedisCacheDemo

[![CI](https://github.com/Anilduz/Redis-In-Memory-Repository-Web/actions/workflows/ci.yml/badge.svg)](https://github.com/Anilduz/Redis-In-Memory-Repository-Web/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)
![Redis](https://img.shields.io/badge/Redis-DC382D?logo=redis&logoColor=white)

The **cache-aside** pattern with ASP.NET Core `IDistributedCache` and Redis, small enough to read in five minutes.

```bash
docker compose up -d
dotnet run --project src/RedisCacheDemo --urls http://localhost:5000
```

```text
GET /products/1  →  {"product":{...},"source":"database","elapsedMs":424.4}
GET /products/1  →  {"product":{...},"source":"cache","elapsedMs":9.5}
```

## How it works

```mermaid
sequenceDiagram
    participant C as Client
    participant S as ProductService
    participant R as Redis
    participant D as Database (simulated, 300 ms)
    C->>S: GET /products/1
    S->>R: GET product:1
    alt hit
        R-->>S: JSON
    else miss
        S->>D: SELECT
        D-->>S: product
        S->>R: SET product:1 (TTL 10 min, sliding 2 min)
    end
    S-->>C: product + source + elapsed
```

- **Reads**: Redis first, database on a miss, then populate the cache
- **Writes**: update the database, then **evict** the key (no stale reads, no write-through race)
- **Expiration**: absolute 10 minutes plus 2 minute sliding window
- **Key prefix**: `redis-cache-demo:` so several apps can share one Redis
- **No Redis?** Leave `ConnectionStrings:redis` empty and the app uses the in-memory `IDistributedCache`

## Endpoints

| Method | Route | |
|---|---|---|
| GET | `/products/{id}` | Read through the cache; response says `cache` or `database` |
| PUT | `/products/{id}` | Update and evict |
| DELETE | `/cache/products/{id}` | Evict manually |

See [`RedisCacheDemo.http`](src/RedisCacheDemo/RedisCacheDemo.http).

## Test

```bash
dotnet test
```

Tests run the real HTTP pipeline (`WebApplicationFactory`) and assert hits, misses, eviction and that 404s are not cached.
