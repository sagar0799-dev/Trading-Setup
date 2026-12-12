FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY backend/ATOS.slnx ./
COPY backend/src/ATOS.Domain/ATOS.Domain.csproj src/ATOS.Domain/
COPY backend/src/ATOS.Application/ATOS.Application.csproj src/ATOS.Application/
COPY backend/src/ATOS.Infrastructure/ATOS.Infrastructure.csproj src/ATOS.Infrastructure/
COPY backend/src/ATOS.Api/ATOS.Api.csproj src/ATOS.Api/
RUN dotnet restore src/ATOS.Api/ATOS.Api.csproj
COPY backend/src/ src/
RUN dotnet publish src/ATOS.Api/ATOS.Api.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 5000
ENV ASPNETCORE_URLS=http://+:5000
ENTRYPOINT ["dotnet", "ATOS.Api.dll"]
