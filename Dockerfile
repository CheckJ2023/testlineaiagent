FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY testlineaiagent.csproj ./
RUN dotnet restore ./testlineaiagent.csproj

COPY . .
RUN dotnet publish ./testlineaiagent.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

ENV ASPNETCORE_URLS=http://0.0.0.0:8080
ENV DOTNET_RUNNING_IN_CONTAINER=true

EXPOSE 8080

COPY --from=build /app/publish .

ENTRYPOINT ["dotnet", "testlineaiagent.dll"]
