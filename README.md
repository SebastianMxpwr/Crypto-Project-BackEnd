# CryptoPulse — back (.NET 10)

Proyecto personal de portafolio, iniciado en 2025 y retomado en 2026. Tiene dos partes:

- **API de precios en vivo** (`src/Crypto.Api`): un `BackgroundService` consulta CoinGecko cada 60 s y empuja los precios por SignalR (`/hubs/prices`). También responde en `GET /api/prices`.
- **Motor de un bot de trading que solo opera en simulación** (`src/Crypto.Core`, `Crypto.MarketData`, `Crypto.Backtest`, `Crypto.Cli`). Usa datos sintéticos (paseo aleatorio geométrico con regímenes de volatilidad y semilla fija), una estrategia de cruce de medias, gestión de riesgo (stop por ATR, tamaño máximo y pérdida diaria máxima que apaga el bot) y un bróker simulado con comisión y slippage.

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
# 3. Walk-forward: elige fast/slow en ventanas de entrenamiento y mide solo fuera de muestra vs comprar y mantener
dotnet run --project src/Crypto.Cli -- walkforward --symbol BTCUSDT --interval 1h [--train 4320 --test 720] [--json reporte.json]
```

La base queda por defecto en `%LOCALAPPDATA%/CryptoPulse/market.db`. Los resultados incluyen comisiones y slippage.

La llave de CoinGecko es opcional; si la tienes, guárdala con `dotnet user-secrets set CoinGecko:ApiKey <llave> --project src/Crypto.Api`. Nunca va en `appsettings`.

El front (Angular 22) está en el repo `Crypto-Project-Front`, rama `v2`.

Datos de precios: [CoinGecko](https://www.coingecko.com).
