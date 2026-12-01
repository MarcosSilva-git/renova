using Renova.Core.Serialization;

namespace Renova.Core.Tests;

public class SecurityTests
{
    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<b>x</b>")]
    [InlineData("ftp://exemplo.com")]
    [InlineData("exemplo.com")]
    public void Link_de_pagamento_so_aceita_http_ou_https(string url) => Assert.Equal("", Urls.Safe(url));

    [Fact]
    public void Link_https_e_mantido() => Assert.Equal("https://registro.br", Urls.Safe(" https://registro.br "));

    [Theory]
    [InlineData("https://lh3.googleusercontent.com/a/abc=s96-c", true)]
    [InlineData("http://lh3.googleusercontent.com/a/abc", false)]
    [InlineData("https://evil.com/pixel.png", false)]
    [InlineData("https://googleusercontent.com.evil.com/x.png", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    public void Foto_do_pedido_de_acesso_so_vem_do_google(string url, bool ok) =>
        Assert.Equal(ok ? url : "", Urls.GooglePhoto(url));
}
