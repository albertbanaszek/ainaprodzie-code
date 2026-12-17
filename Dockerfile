# Expects the app published first: dotnet publish src/Retrofit -c Release -o publish
# Then: docker build -t retrofit:<version> .
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY publish/ .
USER app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
ENTRYPOINT ["dotnet", "Retrofit.dll"]
