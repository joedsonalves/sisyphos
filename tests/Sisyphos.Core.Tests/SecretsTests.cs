using Xunit;

using Sisyphos.Core.Safety;

namespace Sisyphos.Core.Tests;

/// <summary>
/// A key typed into the operator's order is taken out before the order reaches the charter (I5).
/// </summary>
/// <remarks>
/// The keys below open nothing: the Binance pair is the example printed in Binance's own API
/// documentation, and the rest are made up in the shapes the real ones have. The prefixed ones are
/// written in two halves so that no secret scanner reads this file as a leak.
/// </remarks>
public sealed class SecretsTests
{
    [Theory]
    [InlineData("opere com a chave vmPUZE6mv9SD5VNHk4HlWFsOr6aKE2zvsw0MuIgwCIPy6utIco14y7Ju91duEh8A e o secret junto", "long key-shaped")]
    [InlineData("use sk-" + "ant-api03-AbCdEfGhIjKlMnOpQrStUvWxYz0123456789 para o modelo", "known prefix")]
    [InlineData("o token do github é gh" + "p_AbCdEfGhIjKlMnOpQrStUvWxYz0123456789", "known prefix")]
    [InlineData("aws AK" + "IAIOSFODNN7EXAMPLE na conta de teste", "known prefix")]
    [InlineData("BINANCE_API_KEY=abcd1234efgh5678 no .env", "named like a secret")]
    [InlineData("senha: minhasenhaforte1", "named like a secret")]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nMIIEpAIBAAKCAQEA\n-----END RSA PRIVATE KEY-----", "private key")]
    public void A_key_in_the_operators_words_is_found(string words, string kind)
    {
        var found = Assert.Single(Secrets.Find(words));

        Assert.Contains(kind, found.Kind, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"a chave está em C:\Users\romeu\keys\binance.env, na linha BINANCE_API_KEY=")]
    [InlineData("no .env, depois do '=' está a api")]
    [InlineData("a aba da Binance está aberta no Chrome, já logada")]
    [InlineData("volte ao commit 5bd1637f0a4c2e8b9d1e3f5a7c9b1d3e5f7a9c1b se quebrar")]
    [InlineData("o id da sessão é 123e4567-e89b-12d3-a456-426614174000")]
    [InlineData("token_limit: 100000000")]
    [InlineData(@"API_KEY_FILE=C:\keys\binance.txt")]
    [InlineData(@"SECRET_FILE=keys\binance.secret.txt")]
    [InlineData("sisyphos-first-overnight-run-with-candle-h1-2026-09-24")]
    [InlineData("https://testnet.binance.vision/api/v3/order é o endpoint de teste")]
    [InlineData("BINANCE_SECRET=<o secret que está no arquivo>")]
    public void A_pointer_a_hash_or_an_ordinary_word_is_left_alone(string words)
    {
        Assert.Empty(Secrets.Find(words));
    }

    [Fact]
    public void Each_key_is_put_in_its_own_file_and_the_words_carry_the_path()
    {
        using var space = TestWorkspace.Create();
        var folder = Path.Combine(space.Host.Paths.StateRoot, "secrets");
        const string Key = "vmPUZE6mv9SD5VNHk4HlWFsOr6aKE2zvsw0MuIgwCIPy6utIco14y7Ju91duEh8A";
        const string Secret = "NhqPtmdSJYdKjVHjA7PZj4Mge3R5YNiP1e3UZjInClVN65XAbvqqM6A7H5fATj0j";

        var aside = Secrets.SetAside($"opere na Binance com a key {Key} e o secret {Secret}, spot apenas", folder);

        Assert.Equal(2, aside.Files.Count);
        Assert.Equal(Key, File.ReadAllText(aside.Files[0]));
        Assert.Equal(Secret, File.ReadAllText(aside.Files[1]));
        Assert.DoesNotContain(Key, aside.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, aside.Text, StringComparison.Ordinal);
        Assert.Contains(aside.Files[0], aside.Text, StringComparison.Ordinal);
        Assert.StartsWith("opere na Binance com a key [a secret", aside.Text, StringComparison.Ordinal);
        Assert.EndsWith(", spot apenas", aside.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Words_with_no_key_are_returned_as_they_were_and_nothing_is_created()
    {
        using var space = TestWorkspace.Create();
        var folder = Path.Combine(space.Host.Paths.StateRoot, "secrets");

        var aside = Secrets.SetAside("crie um app de hábitos", folder);

        Assert.Equal("crie um app de hábitos", aside.Text);
        Assert.Empty(aside.Files);
        Assert.False(Directory.Exists(folder));
    }
}
