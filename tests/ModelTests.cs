using System.IO;
using System.Net.Http;
using System.Net;
using WhatHaveIDone;
internal static class ModelTests
{
    private sealed class Fake(params int[] codes):HttpMessageHandler
    {
        internal int Sent;
        internal string? Endpoint;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Endpoint=request.RequestUri!.AbsolutePath;
            var response=new HttpResponseMessage((HttpStatusCode)codes[Sent++])
            {Content=new StringContent("""{"candidates":[{"content":{"parts":[{"text":"{\"Suggestions\":[]}"}]}}],"usageMetadata":{"totalTokenCount":130}}""")};
            return Task.FromResult(response);
        }
    }
    internal static void Run(string root,Action<bool,string> check)
    {
        RequestBudget.Folder=Directory.CreateDirectory(Path.Combine(root,"models")).FullName;
        UserOptions.Current=new();
        bool Run(Fake mock,string purpose="background-dream")
        {
            using var http=new HttpClient(mock);
            try
            {
                _=GeminiClient.SendWithFallbackAsync<DreamEngine.Batch>("test","demo",0,1000,1,
                    b=>b.Suggestions!=null,CancellationToken.None,purpose,http).GetAwaiter().GetResult();
                return true;
            }
            catch(InvalidOperationException){return false;}
        }
        var first=new Fake(503,200);
        check(Run(first,"dream")&&first.Sent==2,"A04 503 then 200");
        var exhausted=new Fake(503,503);
        check(!Run(exhausted,"dream")&&exhausted.Sent==2,"R07 two attempts across models");
        var noUpgrade=new Fake(503,200);
        check(!Run(noUpgrade)&&noUpgrade.Sent==1&&noUpgrade.Endpoint!.Contains("flash-lite"),"background failure never upgrades model");
        var limited=new Fake(429);
        check(!Run(limited)&&limited.Sent==1,"A04 429 stops immediately");
        var paused=new Fake(200);
        check(!Run(paused)&&paused.Sent==0,"A04 cooldown prevents retry");
        check(AtomicJson.Load<RequestBudget>(Path.Combine(RequestBudget.Folder,"usage.json"))!.Attempts==2,
            "A04 actual HTTP sends counted");
        var folder=Directory.CreateDirectory(Path.Combine(root,"test-savings")).FullName;
        RequestBudget.Folder=folder;
        var route=new Fake(200,200);
        using var http=new HttpClient(route);
        void Call(string kind) => GeminiClient.SendWithFallbackAsync<DreamEngine.Batch>("test","test",0,4096,1,
            batch=>true,CancellationToken.None,kind,http).GetAwaiter().GetResult();
        Call("auto");
        check(route.Endpoint!.Contains("gemini-3.5-flash-lite"),"background uses economical model");
        Call("manual");
        check(route.Endpoint!.Contains("gemini-4-hydrogen"),"manual retains primary model");
        foreach(var kind in new[]{"background-dream","preference-dream"})
        {
            var cheap=new Fake(200);
            using var local=new HttpClient(cheap);
            GeminiClient.SendWithFallbackAsync<DreamEngine.Batch>("test","test",0,2000,1,
                batch=>batch.Suggestions!=null,CancellationToken.None,kind,local).GetAwaiter().GetResult();
            check(cheap.Endpoint!.Contains("gemini-3.5-flash-lite"),kind+" production route uses lite");
        }
        var now=DateTimeOffset.Now;
        File.WriteAllText(Path.Combine(folder,"opening-"+now.ToString("yyyy-MM")+".json"),"8");
        bool stopped=false;
        try{Call("manual");}catch(InvalidOperationException){stopped=true;}
        check(stopped&&route.Sent==2,"monthly cap blocks before HTTP");
        RequestBudget.Folder=null;
    }
}
