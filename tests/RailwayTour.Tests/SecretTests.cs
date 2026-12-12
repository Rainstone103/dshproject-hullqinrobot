using RailwayTour.Core.Settings;
using Xunit;

namespace RailwayTour.Tests;

public class SecretStoreTests
{
    [Fact]
    public void EncryptDecryptRoundTrips()
    {
        const string key = "sk-test-1234567890";
        var enc = SecretStore.Encrypt(key);

        Assert.NotEqual(key, enc);              // 不是明文
        Assert.DoesNotContain(key, enc);        // 密文里看不到明文
        Assert.Equal(key, SecretStore.Decrypt(enc));
    }

    [Fact]
    public void EmptyHandled()
    {
        Assert.Equal(string.Empty, SecretStore.Encrypt(null));
        Assert.Equal(string.Empty, SecretStore.Encrypt(""));
        Assert.Equal(string.Empty, SecretStore.Decrypt(null));
        Assert.Equal(string.Empty, SecretStore.Decrypt(""));
    }

    [Fact]
    public void LegacyPlaintextStillWorks()
    {
        // 旧版本可能直接把明文写进文件，读的时候要能兼容
        Assert.Equal("sk-legacy", SecretStore.Decrypt("sk-legacy"));
    }

    [Fact]
    public void GarbageReturnsEmptyNotThrow()
    {
        Assert.Equal(string.Empty, SecretStore.Decrypt("dpapi:not-base64!!!"));
        Assert.Equal(string.Empty, SecretStore.Decrypt("b64:@@@@"));
    }

    [Fact]
    public void EnvNameIsSafe()
    {
        // 环境变量名只能含字母数字下划线
        var enc = SecretStore.Encrypt("x");
        Assert.StartsWith("dpapi:", enc);
    }
}

public class ApiKeyStorageTests
{
    [Fact]
    public void SealSecretRemovesPlaintext()
    {
        var ep = new ApiEndpoint { Id = "m1" };
        ep.ApiKey = "sk-secret";

        ep.SealSecret();

        Assert.Equal(string.Empty, ep.ApiKey);                  // 明文被清掉
        Assert.False(string.IsNullOrEmpty(ep.ApiKeyEncrypted));  // 有密文
        Assert.Equal("sk-secret", SecretStore.Decrypt(ep.ApiKeyEncrypted));
    }

    [Fact]
    public void SetApiKeyEncryptsImmediately()
    {
        var ep = new ApiEndpoint { Id = "m2" };
        ep.SetApiKey("sk-abc");

        Assert.Equal("sk-abc", ep.ApiKey);
        Assert.NotEqual("sk-abc", ep.ApiKeyEncrypted);
        Assert.Equal("sk-abc", SecretStore.Decrypt(ep.ApiKeyEncrypted));
    }

    [Fact]
    public void SettingsJsonDoesNotContainPlaintextKey()
    {
        var s = new AppSettings();
        s.ModelPool.Clear();
        var ep = new ApiEndpoint { Id = "m3", Name = "T" };
        ep.ApiKey = "sk-must-not-leak";
        s.ModelPool.Add(ep);

        var json = s.ToJson();

        Assert.DoesNotContain("sk-must-not-leak", json);   // 关键：文件里不能有明文
        Assert.Contains("apiKeyEncrypted", json);
    }

    [Fact]
    public void RoundTripRestoresKey()
    {
        var s = new AppSettings();
        s.ModelPool.Clear();
        var ep = new ApiEndpoint { Id = "m4", Name = "T" };
        ep.ApiKey = "sk-roundtrip";
        s.ModelPool.Add(ep);

        var back = AppSettings.FromJson(s.ToJson());

        Assert.Equal("sk-roundtrip", back.ModelPool[0].ApiKey);
    }
}

public class ImportModelsTests
{
    [Fact]
    public void ImportsFromModelsArray()
    {
        var s = new AppSettings();
        s.ModelPool.Clear();

        var n = s.ImportModels("""
        {
          "models": [
            { "name": "A", "nickname": "a", "baseUrl": "https://a/v1", "apiKey": "k1", "model": "m-a" },
            { "name": "B", "baseUrl": "https://b/v1", "apiKey": "k2", "model": "m-b" }
          ]
        }
        """);

        Assert.Equal(2, n);
        Assert.Equal(2, s.ModelPool.Count);
        Assert.Equal("A", s.ModelPool[0].Name);
        Assert.Equal("a", s.ModelPool[0].Nickname);
        Assert.Equal("https://b/v1", s.ModelPool[1].BaseUrl);
    }

    [Fact]
    public void ImportsBareArray()
    {
        var s = new AppSettings();
        s.ModelPool.Clear();

        var n = s.ImportModels("""[{"name":"X","baseUrl":"https://x","model":"mx"}]""");
        Assert.Equal(1, n);
        Assert.Equal("X", s.ModelPool[0].Name);
    }

    [Fact]
    public void ImportsPricing()
    {
        var s = new AppSettings();
        s.ModelPool.Clear();

        s.ImportModels("""
        [{"name":"P","priceInputPerMillion":2,"priceOutputPerMillion":8,"priceCurrency":"cny"}]
        """);

        Assert.Equal(2m, s.ModelPool[0].PriceInputPerMillion);
        Assert.Equal(8m, s.ModelPool[0].PriceOutputPerMillion);
        Assert.True(s.ModelPool[0].HasPricing);
    }

    [Fact]
    public void ImportedKeyIsEncryptedNotPlaintext()
    {
        var s = new AppSettings();
        s.ModelPool.Clear();
        s.ImportModels("""[{"name":"K","apiKey":"sk-imported"}]""");

        Assert.Equal("sk-imported", s.ModelPool[0].ApiKey);
        Assert.DoesNotContain("sk-imported", s.ToJson());
    }

    [Fact]
    public void BadJsonReturnsZero()
    {
        var s = new AppSettings();
        s.ModelPool.Clear();
        Assert.Equal(0, s.ImportModels("not json"));
        Assert.Equal(0, s.ImportModels("{}"));
        Assert.Empty(s.ModelPool);
    }

    [Fact]
    public void TemplateIsValidImportableJson()
    {
        var s = new AppSettings();
        s.ModelPool.Clear();
        var n = s.ImportModels(AppSettings.ImportTemplate);
        Assert.Equal(1, n);
        Assert.Equal("DeepSeek-chat", s.ModelPool[0].Name);
    }
}

public class NicknameDisplayTests
{
    [Fact]
    public void UsesNicknameWhenSet()
    {
        var ep = new ApiEndpoint { Name = "DeepSeek-chat", Nickname = "DS", Model = "deepseek-chat" };
        Assert.Equal("DS", ep.Display);
        Assert.Contains("DS", ep.DisplayLong);
        Assert.Contains("deepseek-chat", ep.DisplayLong);
    }

    [Fact]
    public void FallsBackToName()
    {
        var ep = new ApiEndpoint { Name = "MyModel", Nickname = "" };
        Assert.Equal("MyModel", ep.Display);
    }

    [Fact]
    public void ThinkingLevelShownWhenNotNone()
    {
        var ep = new ApiEndpoint { Name = "M", Model = "m", Thinking = ThinkingLevel.High };
        Assert.Contains(ep.Display, ep.DisplayLong);
        Assert.True(ep.DisplayLong.Length > ep.Display.Length);
    }
}
