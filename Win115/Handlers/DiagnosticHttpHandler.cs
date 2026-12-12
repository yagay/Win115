using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Win115.Helpers;
namespace Win115.Handlers;
public sealed class DiagnosticHttpHandler:DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        var op=DiagnosticJournal.ApiOperation(request.RequestUri);
        var timer=Stopwatch.StartNew();
        DiagnosticJournal.Record("api_request",op);
        try
        {
            var response=await base.SendAsync(request,token);
            DiagnosticJournal.Record("api_response",op,response.IsSuccessStatusCode?"info":"warning",code:(int)response.StatusCode,elapsedMs:timer.ElapsedMilliseconds);
            return response;
        }
        catch(OperationCanceledException ex){DiagnosticJournal.Record("api_cancel",op,"warning",elapsedMs:timer.ElapsedMilliseconds,exception:ex);throw;}
        catch(Exception ex){DiagnosticJournal.Record("api_error",op,"error",elapsedMs:timer.ElapsedMilliseconds,exception:ex);throw;}
    }
}
