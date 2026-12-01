using Renova.Core.Domain;
using Renova.Core.Models;
using Renova.Core.Serialization;

namespace Renova.Core.Tests;

public class CategoryTests
{
    [Fact]
    public void Dados_novos_comecam_com_as_categorias_padrao() =>
        Assert.Equal(
            new[] { "dominio", "servidor", "armazenamento", "assinatura", "software", "outro" },
            new RenovaData().Categories.Select(c => c.Id));

    [Theory]
    [InlineData("Jogos online", "jogos-online")]
    [InlineData("Educação", "educacao")]
    [InlineData("  Streaming!  ", "streaming")]
    public void Id_da_categoria_vem_do_nome(string label, string expected) =>
        Assert.Equal(expected, Catalog.NewCategoryId(label, []));

    [Fact]
    public void Criar_categoria_gera_id_unico_e_recusa_nome_repetido()
    {
        var data = new RenovaData();

        var streaming = DataOps.AddCategory(data, "Streaming", "#60A5FA");
        var again = DataOps.AddCategory(data, "streaming", "#60A5FA");
        var sameSlug = DataOps.AddCategory(data, "Streaming!", "#60A5FA");

        Assert.Equal("streaming", streaming!.Id);
        Assert.Null(again);
        Assert.Equal("streaming-2", sameSlug!.Id);
        Assert.Null(DataOps.AddCategory(data, "   ", "#000000"));
    }

    [Fact]
    public void So_exclui_categoria_sem_uso()
    {
        var data = new RenovaData { Items = [new() { Id = "i", Name = "x", Category = "dominio", Archived = true }] };

        Assert.Equal(1, DataOps.CategoryUsage(data, "dominio"));
        Assert.False(DataOps.RemoveCategory(data, "dominio"));   // usada (mesmo por item arquivado)
        Assert.True(DataOps.RemoveCategory(data, "software"));
        Assert.DoesNotContain(data.Categories, c => c.Id == "software");
    }

    [Fact]
    public void Categorias_vao_e_voltam_no_json_e_arquivo_antigo_ganha_as_padrao()
    {
        var data = new RenovaData();
        DataOps.AddCategory(data, "Jogos", "#C084FC");
        data.Items.Add(new Item { Id = "i", Name = "Game Pass", Category = "jogos", NextDue = new DateOnly(2026, 12, 1) });

        var back = DataSerializer.Parse(DataSerializer.Serialize(data)).Data!;
        Assert.Contains(back.Categories, c => c.Id == "jogos" && c.Label == "Jogos" && c.Color == "#C084FC");

        var old = DataSerializer.Parse("""{ "version": 1, "items": [ { "name": "x", "amount": 1, "nextDue": "2026-12-01", "category": "dominio" } ] }""").Data!;
        Assert.Equal(6, old.Categories.Count);
        Assert.Equal("Domínio", Catalog.Resolve(old.Categories, "dominio").Label);
    }

    [Fact]
    public void Item_com_categoria_excluida_mostra_o_id_em_cinza()
    {
        var info = Catalog.Resolve(new RenovaData().Categories, "inexistente");
        Assert.Equal("inexistente", info.Label);
        Assert.Equal("#6E747E", info.Color);
    }
}
