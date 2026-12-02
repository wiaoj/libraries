using Microsoft.AspNetCore.Http;
using Wiaoj.Http;
using Wiaoj.Http.AspNetCore;

var tag = EntityTag.Weak("catalog-42");
var context = new DefaultHttpContext();
context.Request.Method = HttpMethods.Get;
context.Request.Headers.IfNoneMatch = "\"catalog-42\"";

if(!ConditionalRequest.TryHandle(context, new ConditionalResponse(true) { Policy = new ConditionalGetPolicy(tag, "public"), StampSuccessfulRead = true }, PreconditionEvaluationOptions.Default) ||
    context.Response.StatusCode != StatusCodes.Status304NotModified ||
    context.Response.Headers.ETag != tag.ToString()) {
    throw new InvalidOperationException("Packed HTTP adapter did not preserve the validator on 304.");
}
Console.WriteLine($"Packed HTTP-only conditional GET smoke passed on .NET {Environment.Version}.");
