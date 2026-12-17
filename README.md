# CryptoPulse

[![CI](https://github.com/SebastianMxpwr/Crypto-Project-BackEnd/actions/workflows/ci.yml/badge.svg)](https://github.com/SebastianMxpwr/Crypto-Project-BackEnd/actions/workflows/ci.yml)

Tablero de criptomonedas en tiempo real con un bot de trading **solo simulado**. Back en .NET 10 y front en Angular 22, en el repo [Crypto-Project-Front](https://github.com/SebastianMxpwr/Crypto-Project-Front). Es un proyecto personal de portafolio: empezó en 2025 como un esqueleto a medias y lo rehice en 2026.

> Simulación educativa. No es asesoría financiera. No hay ejecución real ni llaves de exchange.

![Recorrido por la app](docs/img/demo.gif)

## Qué hace

| Pantalla | Qué muestra |
|----------|-------------|
| Tablero | 5 monedas con precio y cambio en 24 h, empujados por SignalR cada 60 s desde CoinGecko |
| Detalle | Velas de 7 días, 30 días o 1 año (Binance, guardadas en SQLite) y la vela actual se mueve en vivo |
| Bot | Bot en simulación sobre datos sintéticos (demo) o velas reales de Binance (online): marcas de compra y venta, stop, curva de capital y métricas en vivo |
| Backtest | Prueba simple, walk-forward y comparación de 3 estrategias con y sin filtro de régimen, solo fuera de muestra |
| Portafolio | Compras y ventas ficticias con costo promedio y P/L en vivo |

| | |
|---|---|
| ![Detalle](docs/img/detalle.png) | ![Comparar](docs/img/comparar.png) |
| ![Bot](docs/img/bot.png) | ![Portafolio](docs/img/portafolio.png) |

## Lo que encontró el bot

Walk-forward de jun-2022 a dic-2025, fuera de muestra y con comisión y slippage. El último año queda reservado.

| | BTC 1h | BTC 4h | ETH 1h |
|---|---|---|---|
| Mejor estrategia | Ruptura + filtro: −0.4 % | Ruptura + filtro: +18.9 % (PF 1.63, caída 9 %) | Cruce + filtro: +11.7 % |
| Comprar y mantener | +356 % | +358 % | +200 % |

Ninguna estrategia le gana a comprar y mantener en un periodo alcista. El filtro de régimen casi siempre ayuda. La app lo dice tal cual y avisa que quedarse con "la mejor" de varias también es sobreajuste.

## Arquitectura

```
Angular 22 (signals, zoneless) ──HTTP + SignalR──▶ Crypto.Api (Minimal API, hubs /hubs/prices y /hubs/bot)
                                                    ├─ PriceCollector (BackgroundService → CoinGecko)
                                                    ├─ HistoryService (Binance klines → SQLite market.db)
                                                    ├─ BotRunner ─▶ Crypto.Backtest (BotSession, walk-forward, compare)
                                                    │               └─ Crypto.Core (indicadores, estrategias, riesgo, bróker simulado, ledger)
                                                    └─ Portafolio (SQLite portfolio.db)
Crypto.Cli: download, backtest, walkforward y compare desde la terminal
```

Pruebas: xUnit (motor, API con WebApplicationFactory, todo sin red) y Vitest en el front. CI en GitHub Actions en los dos repos.

## Widget de escritorio (Windows)

<img src="docs/img/widget.png" alt="Widget de escritorio" width="300" align="right">

Ventana compacta (WinUI 3) que siempre está a la vista: las 5 monedas con precio y cambio de 24 h, el tipo de cambio USD/MXN (BCE, se refresca cada hora), el estado del bot simulado y un botón para abrir el tablero. Guarda posición y tamaño en `%LOCALAPPDATA%/CryptoPulse/widget.json`.

Necesita la API corriendo (`dotnet run --project src/Crypto.Api --launch-profile http`); si no está, muestra "Sin conexión" y reintenta cada 5 s.

- Visual Studio: abre `CryptoPulse.Widget.slnx`, plataforma **x64** y F5.
- Consola: `dotnet run --project src/Crypto.Widget -p:Platform=x64`.
- Variables opcionales: `CRYPTOPULSE_API` (por omisión `http://localhost:5080`) y `CRYPTOPULSE_WEB` (por omisión `http://localhost:4200`).

El widget no va en `CryptoPulse.slnx` porque WinUI solo compila en Windows.

## Correr con Docker

Con los dos repos en la misma carpeta (`Crypto-Project-BackEnd` y `Crypto-Project-Front`):

```
cd Crypto-Project-BackEnd
docker compose up --build      # app en http://localhost:8080, API en http://localhost:5080
```

Si el front está en otra ruta: `FRONT_DIR=../otra/ruta docker compose up --build`.

## Correr sin Docker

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

Datos de precios: [CoinGecko](https://www.coingecko.com).
