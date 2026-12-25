// Menciones por día (AssetFeed): cuántas publicaciones hablaron de la cripto o la acción cada día, debajo del gráfico diario.
//
// Cómo usarlo: copiá este archivo en ~/Documents/Trading Hub/Indicadores (en Windows, Documentos\Trading Hub\Indicadores),
// definí la variable de entorno ASSETFEED_API_KEY antes de abrir Trading Hub y agregalo a un gráfico diario (D1).
// Datos: https://assetfeed.com/market-data/api?utm_source=github&utm_medium=pr&utm_campaign=integrations&utm_content=trading-hub
//
// Muestra los últimos 7 días que devuelve la API (se puede pedir más en "Días de historia", si la clave los incluye). Los datos llegan con atraso: las velas más nuevas pueden quedar vacías.
// Es información sobre lo que se publica, no un precio ni una señal de compra o venta.
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using TradingHub.Indicators;
using TradingHub.Rendering.Context;
using TradingHub.Rendering.Tools;

public enum AssetFeedClase { Auto, Cripto, Acción, ETF }

[DisplayName("Menciones por día (AssetFeed)")]
[Category("Mis indicadores")]
public class MencionesAssetFeed : Indicator
{
    private const string Api = "https://api.assetfeed.com/api/v2/";
    // los largos que acepta la API
    private static readonly int[] DiasValidos = { 3, 7, 14, 30, 90, 180, 365 };

    // una respuesta buena sirve todo el día (UTC): cambiar de gráfico y volver no gasta otro pedido
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Dia, Respuesta Valor)> Guardadas = new();

    // las pruebas ponen acá una API simulada
    internal static HttpMessageHandler Transporte;

    private readonly CandleDataSeries _serie = new("Menciones", "Menciones")
    {
        UpCandleColor = Color.FromArgb(255, 70, 130, 230),
        DownCandleColor = Color.FromArgb(255, 70, 130, 230),
        DrawCandleBorder = false,
        ShowCurrentValue = false,
    };

    private readonly RenderFont _fuente = new("Arial", 9);
    private AssetFeedClase _clase = AssetFeedClase.Auto;
    private string _activo = "";
    private int _dias = 7;

    private string _pedido;                 // qué se pidió: cambia con el instrumento o la configuración
    private Task<Respuesta> _enCurso;
    private Respuesta _respuesta;
    private DateTime _pedidoEl;
    private string _aviso = "";

    private sealed record Respuesta(string Activo, IReadOnlyDictionary<DateTime, decimal> Valores, string Error);

    public MencionesAssetFeed()
    {
        Panel = IndicatorDataProvider.NewPanel;
        DataSeries[0] = _serie;
        EnableCustomDrawing = true;
        SubscribeToDrawingEvents(DrawingLayouts.Final);
    }

    [Display(Name = "Clase", GroupName = "Activo", Order = 1)]
    public AssetFeedClase Clase
    {
        get => _clase;
        set { _clase = value; RecalculateValues(); }
    }

    /// <summary>Vacío = el del gráfico. Cripto: slug ("bitcoin"); acción o ETF: ticker ("AAPL").</summary>
    [Display(Name = "Activo (vacío = el del gráfico)", GroupName = "Activo", Order = 2)]
    public string Activo
    {
        get => _activo;
        set { _activo = (value ?? "").Trim(); RecalculateValues(); }
    }

    [Display(Name = "Días de historia (3, 7, 14, 30, 90, 180 o 365)", GroupName = "Datos", Order = 3)]
    public int Dias
    {
        get => _dias;
        set { _dias = value; RecalculateValues(); }
    }

    /// <summary>Texto que se ve arriba del panel.</summary>
    internal string Estado
    {
        get
        {
            if (_aviso.Length > 0) return _aviso;
            if (_respuesta == null) return "Cargando menciones…";
            if (_respuesta.Error != null) return _respuesta.Error;
            var dia = _respuesta.Valores.Keys.Max();
            return $"Menciones de {_respuesta.Activo}: {_respuesta.Valores[dia].ToString("N0", CultureInfo.CurrentCulture)} el {dia:dd/MM} (UTC)";
        }
    }

    protected override void OnInitialize() => SubscribeToTimer(TimeSpan.FromMilliseconds(500), Revisar);

    protected override void OnRecalculate()
    {
        _aviso = "";
        if (ChartInfo?.TimeFrame != "Daily")
        {
            _aviso = "Menciones por día: usalo en un gráfico diario (D1).";
            return;
        }

        var clave = Environment.GetEnvironmentVariable("ASSETFEED_API_KEY")?.Trim();
        if (string.IsNullOrEmpty(clave))
        {
            _aviso = "Falta la variable de entorno ASSETFEED_API_KEY.";
            return;
        }

        if (!DiasValidos.Contains(_dias))
        {
            _aviso = "Días de historia tiene que ser 3, 7, 14, 30, 90, 180 o 365.";
            _pedido = null;
            return;
        }

        var (clase, activo, buscar) = ElegirActivo();
        if (clase == null)
        {
            _aviso = "No reconozco este mercado: si es una cripto, acción o ETF, completá Clase y Activo en la configuración.";
            return;
        }

        var dias = _dias;
        var pedido = $"{clase}|{activo}|{buscar}|{dias}";
        if (pedido == _pedido) return;
        _pedido = pedido;
        _pedidoEl = DateTime.UtcNow;
        _respuesta = null;
        var transporte = Transporte;
        var guardado = $"{clave.GetHashCode()}|{pedido}";
        if (Guardadas.TryGetValue(guardado, out var previa) && previa.Dia == DateTime.UtcNow.Date)
        {
            _enCurso = Task.FromResult(previa.Valor);
            return;
        }

        _enCurso = Task.Run(async () =>
        {
            var respuesta = await PedirAsync(transporte, clave, clase, activo, buscar, dias);
            if (respuesta.Error == null) Guardadas[guardado] = (DateTime.UtcNow.Date, respuesta);
            return respuesta;
        });
    }

    protected override void OnCalculate(int bar, decimal value)
    {
        var dia = GetCandle(bar).Time.Date;
        _serie[bar] = _aviso.Length == 0 && _respuesta?.Valores != null && _respuesta.Valores.TryGetValue(dia, out var n)
            ? new Candle(0, n, 0, n)
            : new Candle(); // sin dato: no se dibuja nada (no es lo mismo que cero)
    }

    protected override void OnRender(RenderContext context, DrawingLayouts layout)
    {
        var panel = Container?.Region ?? Rectangle.Empty;
        var colores = ChartInfo.ColorsStore;
        var texto = Estado;
        var tamaño = context.MeasureString(texto, _fuente);
        int x = panel.Left + 8, y = panel.Top + 22;
        context.FillRectangle(colores.BaseBackgroundColor, new Rectangle(x - 4, y - 2, tamaño.Width + 8, tamaño.Height + 4));
        context.DrawString(texto, _fuente, colores.AxisTextColor, x, y);
    }

    // corre en el hilo de la interfaz: recoge la respuesta y, al cambiar el día (UTC), vuelve a pedir
    private void Revisar()
    {
        if (_enCurso is { IsCompleted: true })
        {
            _respuesta = _enCurso.Result;
            _enCurso = null;
            RecalculateValues();
            RedrawChart();
        }
        else if (_enCurso == null && _respuesta != null && DateTime.UtcNow.Date != _pedidoEl.Date)
        {
            _pedido = null;
            RecalculateValues();
        }
    }

    /// <summary>(clase de la API, identificador, símbolo a buscar si es una cripto del gráfico). Clase null = no se sabe.</summary>
    private (string Clase, string Activo, string Buscar) ElegirActivo()
    {
        var simbolo = InstrumentInfo?.Instrument ?? "";
        var mercado = InstrumentInfo?.Exchange ?? "";
        if (mercado.StartsWith("Replay · ")) mercado = mercado["Replay · ".Length..];
        bool cripto = mercado.StartsWith("Binance") || mercado == "Bybit";
        bool bolsaUsa = mercado is "NASDAQ" or "NYSE" or "ARCA" or "NYSEARCA" or "AMEX" or "BATS" or "Alpaca";

        var clase = _clase != AssetFeedClase.Auto ? _clase
            : cripto ? AssetFeedClase.Cripto
            : !bolsaUsa ? AssetFeedClase.Auto
            : mercado is "ARCA" or "NYSEARCA" || simbolo == "QQQ" ? AssetFeedClase.ETF
            : AssetFeedClase.Acción;
        var api = clase switch
        {
            AssetFeedClase.Cripto => "crypto",
            AssetFeedClase.Acción => "stock",
            AssetFeedClase.ETF => "etf",
            _ => null,
        };

        if (api == null) return (null, null, null);
        if (_activo.Length > 0) return (api, api == "crypto" ? _activo.ToLowerInvariant() : _activo.ToUpperInvariant(), null);
        if (api == "crypto") return cripto ? (api, null, Base(simbolo)) : (null, null, null);
        return bolsaUsa ? (api, simbolo, null) : (null, null, null);
    }

    // "BTCUSDT" → BTC, "1000PEPEUSDT" → PEPE, "SOLUSDC_250926" → SOL
    private static string Base(string simbolo)
    {
        var s = simbolo.Split('_', '-')[0];
        foreach (var cotiza in new[] { "FDUSD", "USDT", "USDC", "TUSD", "BUSD", "PERP", "USD", "EUR", "TRY", "BTC", "ETH", "BNB" })
        {
            if (s.Length <= cotiza.Length || !s.EndsWith(cotiza)) continue;
            s = s[..^cotiza.Length];
            break;
        }

        return s.StartsWith("1000") ? s.TrimStart('1').TrimStart('0') : s;
    }

    private static async Task<Respuesta> PedirAsync(HttpMessageHandler transporte, string clave, string clase, string activo, string buscar, int dias)
    {
        try
        {
            using var http = transporte == null ? new HttpClient() : new HttpClient(transporte, disposeHandler: false);
            http.Timeout = TimeSpan.FromSeconds(15);
            http.DefaultRequestHeaders.Authorization = new("Bearer", clave);

            if (buscar != null)
            {
                var (cripto, falla) = await LeerAsync(http, Api + "search_cryptos?query=" + Uri.EscapeDataString(buscar), buscar, dias);
                if (falla != null) return Fallo(falla);
                // vienen ordenadas por ranking: la primera con ese símbolo
                activo = cripto.EnumerateArray()
                    .Where(c => string.Equals(c.GetProperty("symbol").GetString(), buscar, StringComparison.OrdinalIgnoreCase))
                    .Select(c => c.GetProperty("symbol").GetString())
                    .FirstOrDefault();
                if (activo == null) return Fallo($"AssetFeed no encontró {buscar}: escribí su slug en Activo.");
            }

            var url = $"{Api}get_chart_data?class={clase}&identifier={Uri.EscapeDataString(activo)}&kind=mentions&days={dias}";
            var (datos, error) = await LeerAsync(http, url, activo, dias);
            if (error != null) return Fallo(error);

            var valores = new Dictionary<DateTime, decimal>();
            foreach (var p in datos.GetProperty("series").EnumerateArray())
            {
                if (p.GetProperty("value").ValueKind != JsonValueKind.Number) continue; // null = no hay dato
                var dia = DateTime.ParseExact(p.GetProperty("date").GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                valores[dia] = p.GetProperty("value").GetDecimal();
            }

            return valores.Count == 0 ? Fallo($"AssetFeed: sin datos de {activo} en los últimos días.") : new Respuesta(activo, valores, null);
        }
        catch (Exception)
        {
            // sin red, demora, JSON inesperado o una clave con caracteres inválidos; el detalle podría incluir la clave
            return Fallo("AssetFeed: no se pudo leer la respuesta.");
        }
    }

    private static async Task<(JsonElement Datos, string Error)> LeerAsync(HttpClient http, string url, string activo, int dias)
    {
        using var resp = await http.GetAsync(url);
        if (!resp.IsSuccessStatusCode)
            return (default, resp.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "AssetFeed no aceptó la clave: revisá ASSETFEED_API_KEY.",
                HttpStatusCode.Forbidden when await CodigoAsync(resp) == "tier_restricted" =>
                    $"AssetFeed: esta clave no incluye {dias} días; usá 7 o menos.",
                HttpStatusCode.Forbidden => "AssetFeed rechazó la clave.",
                HttpStatusCode.UnprocessableEntity => $"AssetFeed no tiene menciones de {activo}.",
                HttpStatusCode.TooManyRequests => "AssetFeed: esta clave no tiene más pedidos por ahora; probá más tarde.",
                _ => $"AssetFeed respondió {(int)resp.StatusCode}.",
            });

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        if (!doc.RootElement.GetProperty("success").GetBoolean()) return (default, "AssetFeed: el pedido falló.");
        return (doc.RootElement.GetProperty("data").Clone(), null);
    }

    private static async Task<string> CodigoAsync(HttpResponseMessage resp)
    {
        try
        {
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return doc.RootElement.GetProperty("error").GetProperty("code").GetString();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Respuesta Fallo(string error) => new(null, null, error);
}
