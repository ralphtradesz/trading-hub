using System.Diagnostics;
using System.Net;
using System.Reflection;
using SkiaSharp;
using TradingHub.Charting;
using TradingHub.Charting.Rendering;
using TradingHub.Data;
using TradingHub.Feeds;
using TradingHub.Indicators;
using TradingHub.Market;
using TradingHub.Scripting;

namespace TradingHub.Tests;

/// <summary>El ejemplo examples/Indicadores/AssetFeedMenciones.cs, compilado como lo compila la app, con la API simulada.</summary>
public sealed class AssetFeedMencionesTests : IDisposable
{
    private static readonly Lazy<Type> Compilado = new(Compilar);
    private static readonly DateTime Hoy = DateTime.UtcNow.Date;
    private readonly string? _claveAnterior = Environment.GetEnvironmentVariable("ASSETFEED_API_KEY");
    private readonly FakeApi _api = new();

    public AssetFeedMencionesTests()
    {
        Environment.SetEnvironmentVariable("ASSETFEED_API_KEY", "clave-de-prueba");
        Campo("Transporte").SetValue(null, _api);
        var guardadas = Campo("Guardadas").GetValue(null)!;
        guardadas.GetType().GetMethod("Clear")!.Invoke(guardadas, null);
    }

    public void Dispose()
    {
        Campo("Transporte").SetValue(null, null);
        Environment.SetEnvironmentVariable("ASSETFEED_API_KEY", _claveAnterior);
    }

    [Fact]
    public void Pide_siete_dias_y_dibuja_solo_los_dias_que_llegaron()
    {
        // de hoy-8 a hoy-2, con un día sin dato en el medio
        _api.Body = Serie((-8, "120"), (-7, "135"), (-6, "90"), (-5, "null"), (-4, "160"), (-3, "150"), (-2, "175"));

        var (model, ind) = Grafico("BTCUSDT", "Binance Spot", ChartPeriod.D1);
        Esperar(model, () => Columnas(ind).Count > 0);

        Assert.Equal(
            new[]
            {
                "https://api.assetfeed.com/api/v2/search_cryptos?query=BTC",
                "https://api.assetfeed.com/api/v2/get_chart_data?class=crypto&identifier=BTC&kind=mentions&days=7",
            },
            _api.Pedidos.Select(p => p.Url).ToArray());
        Assert.All(_api.Pedidos, p => Assert.Equal("Bearer clave-de-prueba", p.Authorization));
        Assert.Equal(
            new[] { (-8, 120m), (-7, 135m), (-6, 90m), (-4, 160m), (-3, 150m), (-2, 175m) },
            Columnas(ind).Select(c => ((int)(c.Day - Hoy).TotalDays, c.Value)).ToArray());
        Assert.Contains("BTC", Estado(ind));
        Assert.Contains("175", Estado(ind));

        // redibujar y recalcular no vuelve a pedir
        ind.RecalculateValues();
        for (int i = 0; i < 5; i++) model.Update();
        using var surface = SKSurface.Create(new SKImageInfo(900, 500));
        new ChartRenderer().Render(surface.Canvas, model, 900, 500, new ChartRenderState());
        Assert.Equal(2, _api.Pedidos.Count);
        Assert.Null(model.Indicators[0].Error);
    }

    [Theory]
    [InlineData("ETHUSDT", "Binance Futures", "class=crypto&identifier=ETH")]
    [InlineData("SOLUSDC_250926", "Binance Futures", "class=crypto&identifier=SOL")]
    [InlineData("1000PEPEUSDT", "Bybit", "class=crypto&identifier=PEPE")]
    [InlineData("BTCPERP", "Replay · Bybit", "class=crypto&identifier=BTC")]
    [InlineData("AAPL", "NASDAQ", "class=stock&identifier=AAPL")]
    [InlineData("SPY", "ARCA", "class=etf&identifier=SPY")]
    [InlineData("QQQ", "NASDAQ", "class=etf&identifier=QQQ")]
    public void Reconoce_el_activo_del_grafico(string simbolo, string mercado, string esperado)
    {
        _api.Body = Serie((-2, "10"));

        var (model, ind) = Grafico(simbolo, mercado, ChartPeriod.D1);
        Esperar(model, () => Columnas(ind).Count > 0);

        Assert.Contains(esperado + "&kind=mentions&days=7", _api.Pedidos[^1].Url);
    }

    [Theory]
    [InlineData("ESZ6", "CME", "D1", "Activo")]
    [InlineData("EUR_USD", "OANDA", "D1", "Activo")]
    [InlineData("BTCUSDT", "Binance Spot", "H1", "diario")]
    public void No_pide_nada_si_no_corresponde(string simbolo, string mercado, string periodo, string aviso)
    {
        var (model, ind) = Grafico(simbolo, mercado, ChartPeriod.Parse(periodo));
        for (int i = 0; i < 5; i++) model.Update();

        Assert.Empty(_api.Pedidos);
        Assert.Empty(Columnas(ind));
        Assert.Contains(aviso, Estado(ind));
    }

    [Fact]
    public void Una_cripto_que_la_busqueda_no_encuentra_no_pide_la_serie()
    {
        var (model, ind) = Grafico("ABCXYZUSDT", "Binance Spot", ChartPeriod.D1);
        Esperar(model, () => !Estado(ind).Contains("Cargando"));

        Assert.EndsWith("search_cryptos?query=ABCXYZ", Assert.Single(_api.Pedidos).Url);
        Assert.Contains("Activo", Estado(ind));
    }

    [Fact]
    public void El_activo_se_puede_escribir_a_mano()
    {
        _api.Body = Serie((-2, "10"));
        var ind = Nuevo();
        Propiedad("Activo").SetValue(ind, "GLD");
        Propiedad("Clase").SetValue(ind, Enum.Parse(Propiedad("Clase").PropertyType, "ETF"));

        var (model, _) = Grafico("XAU_USD", "OANDA", ChartPeriod.D1, ind);
        Esperar(model, () => Columnas(ind).Count > 0);

        Assert.Contains("class=etf&identifier=GLD&", Assert.Single(_api.Pedidos).Url);
    }

    [Fact]
    public void Se_pueden_pedir_mas_dias()
    {
        _api.Body = Serie((-2, "10"));
        var ind = Nuevo();
        Propiedad("Dias").SetValue(ind, 30);

        var (model, _) = Grafico("AAPL", "NASDAQ", ChartPeriod.D1, ind);
        Esperar(model, () => Columnas(ind).Count > 0);

        Assert.EndsWith("&days=30", Assert.Single(_api.Pedidos).Url);
    }

    [Fact]
    public void Un_largo_que_la_api_no_acepta_no_se_pide()
    {
        var ind = Nuevo();
        Propiedad("Dias").SetValue(ind, 10);

        var (model, _) = Grafico("AAPL", "NASDAQ", ChartPeriod.D1, ind);
        for (int i = 0; i < 5; i++) model.Update();

        Assert.Empty(_api.Pedidos);
        Assert.Contains("tiene que ser", Estado(ind));
    }

    [Fact]
    public void Otro_panel_del_mismo_activo_reusa_la_respuesta_del_dia()
    {
        _api.Body = Serie((-2, "10"));
        var (uno, primero) = Grafico("AAPL", "NASDAQ", ChartPeriod.D1);
        Esperar(uno, () => Columnas(primero).Count > 0);

        var (dos, segundo) = Grafico("AAPL", "NASDAQ", ChartPeriod.D1);
        Esperar(dos, () => Columnas(segundo).Count > 0);

        Assert.Single(_api.Pedidos);
    }

    [Fact]
    public void Sin_clave_avisa_y_no_pide()
    {
        Environment.SetEnvironmentVariable("ASSETFEED_API_KEY", null);

        var (model, ind) = Grafico("BTCUSDT", "Binance Spot", ChartPeriod.D1);
        for (int i = 0; i < 5; i++) model.Update();

        Assert.Empty(_api.Pedidos);
        Assert.Contains("ASSETFEED_API_KEY", Estado(ind));
    }

    [Theory]
    [InlineData(401, """{"success":false,"error":{"code":"invalid_api_key"}}""", "no aceptó la clave")]
    [InlineData(403, """{"success":false,"error":{"code":"tier_restricted"}}""", "no incluye 7 días")]
    [InlineData(403, """{"success":false}""", "rechazó la clave")]
    [InlineData(422, """{"success":false}""", "no tiene")]
    [InlineData(429, """{"success":false,"error":{"code":"credits_exhausted"}}""", "no tiene más pedidos")]
    [InlineData(500, "<html>", "500")]
    [InlineData(200, "<html>", "no se pudo")]
    [InlineData(200, """{"success":true,"data":{"series":[]}}""", "sin datos")]
    public void Un_error_de_la_api_se_explica_en_el_panel(int estado, string cuerpo, string aviso)
    {
        _api.Status = (HttpStatusCode)estado;
        _api.Body = cuerpo;

        var (model, ind) = Grafico("AAPL", "NASDAQ", ChartPeriod.D1);
        Esperar(model, () => !Estado(ind).Contains("Cargando"));
        ind.RecalculateValues();
        for (int i = 0; i < 5; i++) model.Update();

        Assert.Single(_api.Pedidos); // no reintenta solo
        Assert.Contains(aviso, Estado(ind));
        Assert.Empty(Columnas(ind));
        Assert.DoesNotContain("clave-de-prueba", Estado(ind));
    }

    // ----------------------------------------------------------------- ayudas

    private static (ChartModel, Indicator) Grafico(string simbolo, string mercado, ChartPeriod periodo, Indicator? ind = null)
    {
        var instrumento = new Instrument { Symbol = simbolo, FeedId = "sim", Exchange = mercado, TickSize = 0.01m };
        var data = new InstrumentData(instrumento, new SimulatedFeed());
        long id = 1;
        for (int d = -10; d <= 0; d++)
            data.Trades.Add(new Trade(id++, Hoy.AddDays(d).AddMinutes(1), 100 + d, 1, TradeSide.Buy));
        var model = new ChartModel(data, periodo, new ChartSettings());
        ind ??= Nuevo();
        model.AddIndicator(ind);
        return (model, ind);
    }

    /// <summary>La respuesta llega en otro hilo: se avanza el gráfico (como la UI) hasta que se cumple la condición.</summary>
    private static void Esperar(ChartModel model, Func<bool> listo)
    {
        var reloj = Stopwatch.StartNew();
        while (!listo())
        {
            Assert.True(reloj.Elapsed < TimeSpan.FromSeconds(10), "la respuesta no llegó al gráfico");
            Thread.Sleep(50);
            model.Update();
        }
    }

    private static List<(DateTime Day, decimal Value)> Columnas(Indicator ind)
    {
        var serie = (CandleDataSeries)ind.DataSeries[0];
        var lista = new List<(DateTime, decimal)>();
        for (int bar = 0; bar < ind.CurrentBar; bar++)
            if (serie[bar] is { IsEmpty: false } c)
                lista.Add((ind.GetCandle(bar).Time.Date, c.High));
        return lista;
    }

    private static string Serie(params (int Dia, string Valor)[] puntos)
    {
        var serie = string.Join(",", puntos.Select(p => $$"""{"date":"{{Hoy.AddDays(p.Dia):yyyy-MM-dd}}","value":{{p.Valor}}}"""));
        return $$$"""{"success":true,"data":{"kind":"mentions","days":7,"series":[{{{serie}}}]},"meta":null}""";
    }

    private static Indicator Nuevo() => (Indicator)Activator.CreateInstance(Compilado.Value)!;

    private static FieldInfo Campo(string nombre) => Compilado.Value.GetField(nombre, BindingFlags.Static | BindingFlags.NonPublic)!;

    private static PropertyInfo Propiedad(string nombre) => Compilado.Value.GetProperty(nombre)!;

    private static string Estado(Indicator ind) =>
        (string)ind.GetType().GetProperty("Estado", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(ind)!;

    private static Type Compilar()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "TradingHub.slnx"))) dir = dir.Parent;
        var archivo = Path.Combine(dir!.FullName, "examples", "Indicadores", "AssetFeedMenciones.cs");

        var res = new ScriptCompiler().Compile(new[] { archivo }, "AssetFeedMencionesTest");
        Assert.True(res.Success, string.Join("\n", res.Diagnostics));
        Assert.Empty(res.Diagnostics);
        return res.Assembly!.GetType("MencionesAssetFeed", throwOnError: true)!;
    }

    private sealed class FakeApi : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Body { get; set; } = "";
        public List<(string Url, string? Authorization)> Pedidos { get; } = new();

        private static readonly HashSet<string> Criptos = new()
        {
            "BTC", "ETH", "SOL", "PEPE",
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            lock (Pedidos) Pedidos.Add((url, request.Headers.Authorization?.ToString()));
            var body = Body;
            if (url.Contains("search_cryptos"))
            {
                var q = url[(url.IndexOf("query=", StringComparison.Ordinal) + 6)..];
                var data = Criptos.Contains(q) ? $$"""{"symbol":"{{q}}","name":"{{q}}"}""" : "";
                body = $$"""{"success":true,"data":[{{data}}]}""";
            }

            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(body) });
        }
    }
}
