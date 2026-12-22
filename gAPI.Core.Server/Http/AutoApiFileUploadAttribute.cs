using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace gAPI.Core.Server.Http;

/// <summary>Marks an AutoAPI endpoint whose contract contains multipart file parts.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AutoApiFileUploadAttribute(
    int fileCount)
    : Attribute
    , IAsyncResourceFilter
{
    // ASP.NET Core's default request body constraint is smaller than the default gAPI binary item.
    private const long DefaultHostBodyLimit = 30_000_000;
    private const long MinimumMultipartOverhead = 1024 * 1024;

    public int FileCount { get; } = fileCount;

    // MVC authorization filters run before resource filters. Do not pre-read a controller upload
    // in the minimal-API middleware, which can run before the authentication pipeline.
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (await PrepareAsync(context.HttpContext))
            await next();
        else
            context.Result = new StatusCodeResult(context.HttpContext.Response.StatusCode);
    }

    public static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var metadata = context.GetEndpoint()?.Metadata;
        var upload = metadata?.GetMetadata<AutoApiFileUploadAttribute>();
        if (upload is null || metadata?.GetMetadata<ControllerActionDescriptor>() != null ||
            await upload.PrepareAsync(context))
            await next(context);
    }

    private async Task<bool> PrepareAsync(HttpContext context)
    {
        var request = context.Request;
        if (request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) != true)
            return true;

        // Configure the request and form reader before MVC/Minimal APIs start model binding.
        // Keep ordinary form-field limits intact, and allow space for fields, headers and boundaries.
        var maxBytes = AutoApiBinary.MaxItemBytes(request);
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        var configured = context.RequestServices.GetService<IOptions<FormOptions>>()?.Value ?? new FormOptions();
        var requestLimit = (long)maxBytes * FileCount + Math.Max(MinimumMultipartOverhead, configured.ValueLengthLimit);
        var sizeFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false })
        {
            // Lift only the default host limit. Preserve a more restrictive explicitly configured one.
            if (sizeFeature.MaxRequestBodySize is long hostLimit && hostLimit != DefaultHostBodyLimit)
                requestLimit = Math.Min(requestLimit, hostLimit);
            sizeFeature.MaxRequestBodySize = requestLimit;
        }

        if (request.ContentLength > requestLimit)
        {
            context.Response.StatusCode = StatusCodes.Status413RequestEntityTooLarge;
            return false;
        }

        // Hosts without a writable body-size feature still need a limit for chunked/missing-length bodies.
        if (sizeFeature is not { IsReadOnly: false })
        {
            if (request.Body.CanSeek && request.Body.Length - request.Body.Position > requestLimit)
            {
                context.Response.StatusCode = StatusCodes.Status413RequestEntityTooLarge;
                return false;
            }
            request.EnableBuffering(configured.MemoryBufferThreshold, requestLimit);
        }

        var formOptions = new FormOptions
        {
            BufferBody = configured.BufferBody,
            MemoryBufferThreshold = configured.MemoryBufferThreshold,
            BufferBodyLengthLimit = configured.BufferBodyLengthLimit == FormOptions.DefaultBufferBodyLengthLimit
                ? Math.Max(requestLimit, configured.BufferBodyLengthLimit) : configured.BufferBodyLengthLimit,
            ValueCountLimit = configured.ValueCountLimit,
            KeyLengthLimit = configured.KeyLengthLimit,
            ValueLengthLimit = configured.ValueLengthLimit,
            MultipartBoundaryLengthLimit = configured.MultipartBoundaryLengthLimit,
            MultipartHeadersCountLimit = configured.MultipartHeadersCountLimit,
            MultipartHeadersLengthLimit = configured.MultipartHeadersLengthLimit,
            MultipartBodyLengthLimit = configured.MultipartBodyLengthLimit == FormOptions.DefaultMultipartBodyLengthLimit
                ? Math.Max(maxBytes, configured.ValueLengthLimit)
                : Math.Min(configured.MultipartBodyLengthLimit, Math.Max(maxBytes, configured.ValueLengthLimit))
        };

        // Read once; ASP.NET then binds the original IFormFile instances (including metadata) and scalar fields.
        try
        {
            var form = await request.ReadFormAsync(formOptions, request.HttpContext.RequestAborted);
            if (form.Files.Any(file => file.Length < 0 || file.Length > maxBytes))
            {
                context.Response.StatusCode = StatusCodes.Status413RequestEntityTooLarge;
                return false;
            }
        }
        catch (BadHttpRequestException ex)
        {
            context.Response.StatusCode = ex.StatusCode;
            return false;
        }
        catch (InvalidDataException ex)
        {
            context.Response.StatusCode = ex.Message.Contains("body length limit", StringComparison.OrdinalIgnoreCase)
                ? StatusCodes.Status413RequestEntityTooLarge : StatusCodes.Status400BadRequest;
            return false;
        }

        catch (IOException ex) when (ex.Message.Contains("Buffer limit exceeded", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status413RequestEntityTooLarge;
            return false;
        }

        return true;
    }
}
