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

La llave de CoinGecko es opcional; si la tienes, guárdala con `dotnet user-secrets set CoinGecko:ApiKey <llave> --project src/Crypto.Api`. Nunca va en `appsettings`.

El front (Angular 22) está en el repo `Crypto-Project-Front`, rama `v2`.

Datos de precios: [CoinGecko](https://www.coingecko.com).
