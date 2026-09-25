using System.Reflection.Metadata;
using System.Threading.Tasks.Sources;
using SuperDownload.Core;
using SuperDownload.Core.Requests;

public class Program
{
    public static async Task Main(string[] args)
    {
        HttpClient client = new HttpClient();
        CancellationTokenSource cts = new CancellationTokenSource();

        HttpHeadRequest headRequest = new HttpHeadRequest(client);

        string testUrl = "https://download-cdn.jetbrains.com/rider/JetBrains.Rider-2026.2.2.exe";
        
        HttpHeadRequestItem headRequestItem = await headRequest.GetHeadAsync(testUrl, cts.Token);
        
        var info = string.Join("\n", headRequestItem.GetType().GetProperties()
            .Select(p => $"{p.Name}: {p.GetValue(headRequestItem)}"));

        Console.WriteLine(info);
    }
}