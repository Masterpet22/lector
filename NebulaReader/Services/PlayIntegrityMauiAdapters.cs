using System.Buffers;
using System.Net;
using System.Text;
using System.Text.Json;

namespace NebulaReader.Services;

/// <summary>Almacena el sobre firmado `ES256` en <c>SecureStorage</c> sin guardar tokens ni secretos.</summary>
public sealed class SecureStoragePlayIntegrityCacheStore : IPlayIntegrityCacheStore
{
    private const string CacheKey = "play_integrity_signed_envelope_v1";

    public async Task<PlayIntegritySignedEnvelope?> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var raw = await AppSecureStorage.GetAsync(CacheKey).ConfigureAwait(false);
            return PlayIntegritySignedEnvelope.TryFromJson(raw);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("PlayIntegrity: no se pudo leer el caché firmado en SecureStorage", ex);
            return null;
        }
    }

    public async Task SaveAsync(PlayIntegritySignedEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await AppSecureStorage.SetAsync(CacheKey, envelope.ToJson()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("PlayIntegrity: no se pudo guardar el caché firmado en SecureStorage", ex);
        }
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            AppSecureStorage.Remove(CacheKey);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("PlayIntegrity: no se pudo limpiar el caché firmado en SecureStorage", ex);
        }
        return Task.CompletedTask;
    }
}

/// <summary>Adaptador de conectividad MAUI que notifica cuando el dispositivo recupera acceso a internet.</summary>
public sealed class MauiPlayIntegrityConnectivity : IPlayIntegrityConnectivity, IDisposable
{
    private bool _wasConnected;

    public MauiPlayIntegrityConnectivity()
    {
        _wasConnected = IsConnected;
        Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
    }

    public bool IsConnected => Connectivity.Current.NetworkAccess == NetworkAccess.Internet;

    public event EventHandler? ConnectivityRestored;

    private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e)
    {
        var nowConnected = e.NetworkAccess == NetworkAccess.Internet;
        var restored = nowConnected && !_wasConnected;
        _wasConnected = nowConnected;
        if (restored)
            ConnectivityRestored?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
    }
}

/// <summary>
/// Cliente HTTPS sin reflexión (compatible con Trimming/R8) para enviar tokens de Play Integrity
/// al Worker de verificación de Nebula Reader.
/// </summary>
public sealed class PlayIntegrityBackendClient : IPlayIntegrityBackendClient
{
    private const string DeviceInstallIdPrefKey = "play_integrity_install_id_v1";
    private readonly HttpClient _httpClient;
    private readonly PlayIntegrityConfig _config;

    public PlayIntegrityBackendClient(HttpClient httpClient, PlayIntegrityConfig config)
    {
        _httpClient = httpClient;
        _config = config;
    }

    public static string GetOrCreateAnonymousInstallId()
    {
        var existing = AppPreferences.Get(DeviceInstallIdPrefKey, string.Empty);
        if (!string.IsNullOrWhiteSpace(existing))
            return existing;

        var generated = Guid.NewGuid().ToString("N");
        AppPreferences.Set(DeviceInstallIdPrefKey, generated);
        return generated;
    }

    public async Task<PlayIntegrityBackendResult> VerifyTokenAsync(
        PlayIntegrityBackendRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_config.IsBackendConfigured)
        {
            return new PlayIntegrityBackendResult(
                IsSuccess: false,
                SignedEnvelope: null,
                ErrorCode: "BACKEND_NOT_CONFIGURED",
                ErrorMessage: "El servidor de verificación HTTPS no está configurado.",
                IsRetryable: false);
        }

        var bodyJson = SerializeRequest(request);
        using var message = new HttpRequestMessage(HttpMethod.Post, _config.VerificationEndpointUrl)
        {
            Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
        };
        message.Headers.TryAddWithoutValidation("X-Nebula-Device-Id", request.DeviceId);

        try
        {
            using var response = await _httpClient.SendAsync(message, cancellationToken).ConfigureAwait(false);
            var responseText = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var (errCode, errMsg) = TryReadError(responseText);
                var retryable = response.StatusCode is HttpStatusCode.TooManyRequests
                    or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable
                    or HttpStatusCode.GatewayTimeout;
                return new PlayIntegrityBackendResult(
                    IsSuccess: false,
                    SignedEnvelope: null,
                    ErrorCode: errCode ?? $"HTTP_{(int)response.StatusCode}",
                    ErrorMessage: errMsg ?? "El servidor de verificación devolvió un error.",
                    IsRetryable: retryable);
            }

            using var doc = JsonDocument.Parse(responseText);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("ok", out var okEl) ||
                okEl.ValueKind != JsonValueKind.True ||
                !root.TryGetProperty("signedEnvelope", out var envEl))
            {
                return new PlayIntegrityBackendResult(
                    IsSuccess: false,
                    SignedEnvelope: null,
                    ErrorCode: "INVALID_BACKEND_RESPONSE",
                    ErrorMessage: "La respuesta del servidor de verificación no tiene el formato esperado.",
                    IsRetryable: true);
            }

            var envelope = PlayIntegritySignedEnvelope.TryFromJsonElement(envEl);
            if (envelope == null)
            {
                return new PlayIntegrityBackendResult(
                    IsSuccess: false,
                    SignedEnvelope: null,
                    ErrorCode: "INVALID_SIGNED_ENVELOPE",
                    ErrorMessage: "El sobre firmado recibido del servidor está incompleto.",
                    IsRetryable: true);
            }

            return new PlayIntegrityBackendResult(
                IsSuccess: true,
                SignedEnvelope: envelope,
                ErrorCode: null,
                ErrorMessage: null,
                IsRetryable: false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            DiagnosticLog.Write("PlayIntegrity: error de red al consultar el servidor de verificación", ex);
            return new PlayIntegrityBackendResult(
                IsSuccess: false,
                SignedEnvelope: null,
                ErrorCode: "NETWORK_ERROR",
                ErrorMessage: "No se pudo conectar con el servidor de verificación.",
                IsRetryable: true);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("PlayIntegrity: error inesperado al procesar la respuesta del backend", ex);
            return new PlayIntegrityBackendResult(
                IsSuccess: false,
                SignedEnvelope: null,
                ErrorCode: "BACKEND_CLIENT_ERROR",
                ErrorMessage: "No se pudo completar la verificación con el servidor.",
                IsRetryable: true);
        }
    }

    private static string SerializeRequest(PlayIntegrityBackendRequest request)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("token", request.Token);
            writer.WriteString("requestHash", request.RequestHash);
            writer.WriteString("appVersion", request.AppVersion);
            writer.WriteString("channel", request.Channel);
            writer.WriteString("deviceId", request.DeviceId);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static (string? Code, string? Message) TryReadError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("error", out var errEl) &&
                errEl.ValueKind == JsonValueKind.Object)
            {
                var code = errEl.TryGetProperty("code", out var cEl) && cEl.ValueKind == JsonValueKind.String
                    ? cEl.GetString()
                    : null;
                var msg = errEl.TryGetProperty("message", out var mEl) && mEl.ValueKind == JsonValueKind.String
                    ? mEl.GetString()
                    : null;
                return (code, msg);
            }
        }
        catch (JsonException)
        {
            // Ignorar respuestas no JSON.
        }
        return (null, null);
    }
}
