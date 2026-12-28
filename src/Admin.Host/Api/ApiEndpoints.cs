using Microsoft.AspNetCore.Http.HttpResults;

namespace Admin.Host.Api;

public static class ApiEndpoints
{
    public static IEndpointRouteBuilder MapApi(this IEndpointRouteBuilder app)
    {
        app.MapGet(
            "/api/catalog/operations",
            async (ApiCatalog catalog, CancellationToken cancellationToken) =>
                TypedResults.Ok(await catalog.GetAsync(cancellationToken)));

        app.MapPost(
            "/api/catalog/reload",
            async (ApiCatalog catalog, CancellationToken cancellationToken) =>
                TypedResults.Ok(await catalog.ReloadAsync(cancellationToken)));

        app.MapPost(
            "/api/catalog/baseline/{service}",
            async Task<Results<Ok<ApiCatalogView>, ProblemHttpResult>> (
                string service,
                AcceptBaselineRequest request,
                ApiCatalog catalog,
                CancellationToken cancellationToken) =>
            {
                AcceptResult result = await catalog.AcceptAsync(service, request.Document, cancellationToken);

                return result.Outcome switch
                {
                    AcceptOutcome.Accepted => TypedResults.Ok(result.View!),
                    AcceptOutcome.NoDocument => TypedResults.Problem(
                        statusCode: StatusCodes.Status404NotFound,
                        title: "No document",
                        detail: $"No OpenAPI document has been fetched for '{service}'."),
                    AcceptOutcome.Moved => TypedResults.Problem(
                        statusCode: StatusCodes.Status409Conflict,
                        title: "The document has moved",
                        detail: $"'{service}' has been fetched again since these changes were shown. "
                            + "Reload, and read what changed."),
                    _ => TypedResults.Problem(
                        statusCode: StatusCodes.Status500InternalServerError,
                        title: "Baseline not written",
                        detail: result.Error),
                };
            });

        app.MapPost(
            "/api/proxy",
            async Task<Results<Ok<ProxyResult>, ProblemHttpResult>> (
                ProxyRequest request,
                RequestProxy proxy,
                CancellationToken cancellationToken) =>
                proxy.Validate(request) is string problem
                    ? TypedResults.Problem(
                        statusCode: StatusCodes.Status400BadRequest,
                        title: "Request not sent",
                        detail: problem)
                    : TypedResults.Ok(await proxy.SendAsync(request, cancellationToken)));

        app.MapPost(
            "/api/product-images/upload",
            async Task<Results<Ok<ProxyResult>, ProblemHttpResult>> (
                ProductImageUploadRequest request,
                ProductImageUploader uploader,
                CancellationToken cancellationToken) =>
                uploader.Validate(request) is string problem
                    ? TypedResults.Problem(
                        statusCode: StatusCodes.Status400BadRequest,
                        title: "Upload not sent",
                        detail: problem)
                    : TypedResults.Ok(await uploader.SendAsync(request, cancellationToken)));

        return app;
    }
}

/// <summary>
/// The document to accept, as <see cref="OpenApiChanges.Document"/> named it to the operator who read its changes.
/// </summary>
public sealed record AcceptBaselineRequest(string? Document);
