# CryptoPulse — back (.NET 10)

Proyecto personal de portafolio, iniciado en 2025 y retomado en 2026. Tiene dos partes:

- **API de precios en vivo** (`src/Crypto.Api`): un `BackgroundService` consulta CoinGecko cada 60 s y empuja los precios por SignalR (`/hubs/prices`). También responde en `GET /api/prices`.
- **Motor de un bot de trading que solo opera en simulación** (`src/Crypto.Core`, `Crypto.MarketData`, `Crypto.Backtest`, `Crypto.Cli`). Usa datos sintéticos (paseo aleatorio geométrico con regímenes de volatilidad y semilla fija), tres estrategias (cruce de medias, reversión a la media y ruptura) con filtro de régimen opcional, gestión de riesgo (stop por ATR, tamaño máximo y pérdida diaria máxima que apaga el bot) y un bróker simulado con comisión y slippage.

> Simulación educativa. No es asesoría financiera. No hay ejecución real ni llaves de exchange.

## Correr

```
dotnet test CryptoPulse.slnx
dotnet run --project src/Crypto.Api --launch-profile http      # http://localhost:5080
dotnet run --project src/Crypto.Cli -- --seed 42 --candles 5000 --fast 20 --slow 50
```

### Backtest con historial real (solo datos de mercado públicos, sin llaves)

```
# 1. Descarga velas de data-api.binance.vision a SQLite (incremental: repetirlo solo trae las nuevas)
dotnet run --project src/Crypto.Cli -- download --symbol BTCUSDT --interval 1h --from 2022-01-01 [--db ruta]
# 2. Backtest sobre lo descargado (sin subcomando = datos sintéticos, como antes)
dotnet run --project src/Crypto.Cli -- backtest --source db --symbol BTCUSDT --interval 1h [--from --to] [--fast 20 --slow 50]
# 3. Walk-forward: elige parámetros de una rejilla fija en ventanas de entrenamiento y mide solo fuera de muestra vs comprar y mantener
dotnet run --project src/Crypto.Cli -- walkforward --symbol BTCUSDT --interval 1h [--train 4320 --test 720] [--json reporte.json]
# 4. Comparación seria: 3 estrategias x {sin filtro, con filtro de régimen}, walk-forward, solo fuera de muestra
dotnet run --project src/Crypto.Cli -- compare --symbol BTCUSDT --interval 1h [--until 2025-01-01] [--include-holdout]
```

### Estrategias

`--strategy sma-cross|mean-reversion|breakout`, `--param clave=valor` (repetible) y `--regime` valen en `backtest` y `walkforward`; `GET /api/strategies` lista parámetros, rangos y valores por defecto.

| id | Reglas | Rejilla de walk-forward |
|----|--------|-------------------------|
| `sma-cross` | compra al cruzar la media rápida sobre la lenta (fast < slow) | fast {10,20,30} x slow {50,100,150} |
| `mean-reversion` | entra con z <= -entryZ, sale con z >= exitZ (exitZ > -entryZ) | lookback {20,50} x entryZ {1.5,2,2.5}, exitZ 0 |
| `breakout` | entra al romper el máximo de las N velas previas, sale al perder el mínimo de las M previas (exitN < entryN) | (20,10), (55,10), (55,20) |

Filtro de régimen (fijo, no se optimiza): tendencia = cierre > SMA(200) y Efficiency Ratio(20) >= 0.3; lateral = ER(20) < 0.3. `sma-cross` y `breakout` solo entran en tendencia, `mean-reversion` solo en lateral; las salidas nunca se filtran.

`compare` deja fuera por defecto el último año (`--until` = hoy menos 365 días, o `--include-holdout` para usar todo): quedarse con la mejor de varias estrategias también es sobreajuste, así que la elegida se confirma en ese año reservado. Ventanas por defecto: 180 días de entrenamiento y 30 de prueba. API: `POST /api/backtest/compare`.

La base queda por defecto en `%LOCALAPPDATA%/CryptoPulse/market.db`. Los resultados incluyen comisiones y slippage.

La llave de CoinGecko es opcional; si la tienes, guárdala con `dotnet user-secrets set CoinGecko:ApiKey <llave> --project src/Crypto.Api`. Nunca va en `appsettings`.

### Portafolio simulado

Registro manual de compras y ventas ficticias con costo promedio (sin saldo en efectivo ni comisiones). Se guarda en `Portfolio:DbPath` (por omisión `%LOCALAPPDATA%/CryptoPulse/portfolio.db`, aparte de `market.db` porque son datos del usuario).

| Endpoint | Qué hace |
|----------|----------|
| `GET /api/portfolio` | posiciones y totales con valor y P/L (`null` si falta el precio) |
| `GET /api/portfolio/trades` | historial, de la más reciente a la más vieja |
| `POST /api/portfolio/trades` | `{ coinId, side: "buy"\|"sell", quantity, priceUsd?, executedAt? }`; sin precio usa el actual. 400 datos inválidos, 409 sobreventa, 503 sin precio |
| `DELETE /api/portfolio/trades/{id}` | 204; 404 si no existe; 409 si deja saldo negativo |

El front (Angular 22) está en el repo `Crypto-Project-Front`, rama `v2`.

Datos de precios: [CoinGecko](https://www.coingecko.com).
