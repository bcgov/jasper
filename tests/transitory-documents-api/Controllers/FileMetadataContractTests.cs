using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Scv.Models.Document;
using Scv.TdApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using Xunit;
using LegacyFileMetadataDto = TDCommon.Clients.DocumentsServices.FileMetadataDto;

namespace tests.tdApi.Tests.Controllers;

public class FileMetadataContractTests
{
    [Theory]
    [InlineData(@"CTR001\Bail\Applications")]
    [InlineData("")]
    [InlineData(null)]
    public void SearchFileMetadata_SerializesRelativeDirectoryAsAnAdditiveProperty(string relativeDirectory)
    {
        using var services = CreateApiServices();
        var settings = services.GetRequiredService<IOptions<MvcNewtonsoftJsonOptions>>().Value.SerializerSettings;
        var file = new FileMetadataDto
        {
            FileName = "document.pdf",
            Extension = ".pdf",
            SizeBytes = 12345,
            CreatedUtc = new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc),
            RelativePath = "region/location/date/document.pdf",
            MatchedRoomFolder = "CTR001",
            RelativeDirectory = relativeDirectory
        };

        var json = JsonConvert.SerializeObject(new[] { file }, settings);
        var document = Assert.IsType<JObject>(Assert.Single(JArray.Parse(json)));

        var expected = new JObject
        {
            ["fileName"] = file.FileName,
            ["extension"] = file.Extension,
            ["sizeBytes"] = file.SizeBytes,
            ["createdUtc"] = file.CreatedUtc,
            ["relativePath"] = file.RelativePath,
            ["matchedRoomFolder"] = file.MatchedRoomFolder
        };
        if (relativeDirectory != null)
        {
            expected["relativeDirectory"] = relativeDirectory;
        }

        Assert.True(JToken.DeepEquals(expected, document), json);
        Assert.Equal(relativeDirectory, document.ToObject<FileMetadataDto>(JsonSerializer.Create(settings)).RelativeDirectory);

        var legacyFile = Assert.Single(JsonConvert.DeserializeObject<LegacyFileMetadataDto[]>(json));
        Assert.Equal(file.RelativePath, legacyFile.RelativePath);
        Assert.Equal(file.MatchedRoomFolder, legacyFile.MatchedRoomFolder);
    }

    [Fact]
    public void SearchFileMetadata_DeclaresRelativeDirectoryAsAnOptionalNullableString()
    {
        using var services = CreateApiServices();
        var contractResolver = services.GetRequiredService<ISerializerDataContractResolver>();
        var generator = new SchemaGenerator(new SchemaGeneratorOptions(), contractResolver);
        var schemas = new SchemaRepository();

        var reference = generator.GenerateSchema(typeof(FileMetadataDto), schemas);

        var schema = schemas.Schemas[reference.Reference.Id];
        var directory = schema.Properties["relativeDirectory"];
        Assert.Equal("string", directory.Type);
        Assert.True(directory.Nullable);
        Assert.DoesNotContain("relativeDirectory", schema.Required);
    }

    private static ServiceProvider CreateApiServices()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                ["SplunkCollectorUrl"] = "https://localhost",
                ["SplunkToken"] = "test-token"
            })
            .Build();
        var services = new ServiceCollection();
        new Startup(configuration).ConfigureServices(services);

        return services.BuildServiceProvider();
    }
}
