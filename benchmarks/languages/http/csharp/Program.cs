using System.Text.Json.Serialization;

var builder = WebApplication.CreateSlimBuilder(args);
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:18090");
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, ItemContext.Default));

var app = builder.Build();
app.MapGet("/plain", () => "Hello, World!");
app.MapGet("/items", Items);
app.MapGet("/items/{id}", (string id) => id);
app.MapPost("/items", (Item item) => item);
app.Run();

static List<Item> Items()
{
    var list = new List<Item>();
    for (var i = 0; i < 10; i++)
    {
        list.Add(new Item(i, $"item {i}", 1.5 * i, ["a", "b"]));
    }

    return list;
}

internal sealed record Item(int Id, string Name, double Price, List<string> Tags);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Item))]
[JsonSerializable(typeof(List<Item>))]
internal sealed partial class ItemContext : JsonSerializerContext;
