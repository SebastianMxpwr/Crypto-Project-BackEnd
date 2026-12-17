FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Crypto.Api -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
RUN mkdir /data && chown app:app /data
ENV ASPNETCORE_URLS=http://+:8080 \
    MarketData__DbPath=/data/market.db \
    Portfolio__DbPath=/data/portfolio.db
VOLUME /data
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Crypto.Api.dll"]
