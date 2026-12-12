using System.Text.Json.Nodes;

namespace CatalogBuilder.Sources;

public sealed record PokeApiSpecies(
    int Dex,
    int? Generation,
    IReadOnlyDictionary<string, string> Names,
    IReadOnlyDictionary<string, string> FlavorText,
    IReadOnlyList<string> Types,
    IReadOnlyList<int> EvolutionChain);

/// <summary>
/// Species/lore from the PokéAPI GraphQL endpoint (two requests instead of ~3,000 REST calls). The endpoint moved from
/// beta.pokeapi.co/graphql/v1beta to graphql.pokeapi.co/v1beta2, whose tables drop the <c>pokemon_v2_</c> prefix.
/// </summary>
public sealed class PokeApiClient(Http http)
{
    private const string GraphQlUrl = "https://graphql.pokeapi.co/v1beta2";

    public async Task<IReadOnlyList<PokeApiSpecies>> GetSpeciesAsync(IReadOnlyCollection<string> languages, CancellationToken ct)
    {
        var langs = string.Join(",", languages.Append("ja").Distinct().Select(l => $"\"{l}\""));
        var speciesQuery =
            "{ pokemonspecies(order_by:{id:asc}) { id generation_id evolution_chain_id " +
            $"names: pokemonspeciesnames(where:{{language:{{name:{{_in:[{langs}]}}}}}}) {{ name language {{ name }} }} " +
            $"flavor: pokemonspeciesflavortexts(where:{{language:{{name:{{_in:[{langs}]}}}}}}, order_by:{{version_id:desc}}) {{ flavor_text language {{ name }} }} " +
            "pokemons(where:{is_default:{_eq:true}}) { pokemontypes(order_by:{slot:asc}) { type { name } } } } }";
        var chainQuery =
            "{ evolutionchain { id pokemonspecies(order_by:{order:asc}) { id } } }";

        var species = await QueryAsync(speciesQuery, ct);
        var chains = (await QueryAsync(chainQuery, ct))["evolutionchain"]!.AsArray()
            .ToDictionary(c => (int)c!["id"]!, c => c!["pokemonspecies"]!.AsArray().Select(s => (int)s!["id"]!).ToList());

        return species["pokemonspecies"]!.AsArray().Select(s =>
        {
            var names = s!["names"]!.AsArray()
                .GroupBy(n => (string)n!["language"]!["name"]!)
                .ToDictionary(g => g.Key, g => (string)g.First()!["name"]!);
            // Newest version first; keep the first text per language, whitespace normalized.
            var flavor = s["flavor"]!.AsArray()
                .GroupBy(f => (string)f!["language"]!["name"]!)
                .Where(g => languages.Contains(g.Key))
                .ToDictionary(g => g.Key, g => string.Join(' ', ((string)g.First()!["flavor_text"]!).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
            var types = s["pokemons"]!.AsArray().FirstOrDefault()?["pokemontypes"]?.AsArray()
                .Select(t => (string)t!["type"]!["name"]!).ToList() ?? [];
            var chainId = (int?)s["evolution_chain_id"];
            return new PokeApiSpecies((int)s["id"]!, (int?)s["generation_id"], names, flavor, types,
                chainId is { } id && chains.TryGetValue(id, out var chain) ? chain : []);
        }).ToList();
    }

    private async Task<JsonNode> QueryAsync(string query, CancellationToken ct)
    {
        var json = await http.PostGraphQlAsync(GraphQlUrl, query, ct);
        return json["data"] ?? throw new InvalidOperationException("PokéAPI GraphQL returned no data: " + json["errors"]?.ToJsonString());
    }
}
