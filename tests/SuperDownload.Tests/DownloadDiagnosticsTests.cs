using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.Core.Engine;

namespace SuperDownload.Tests;

[TestClass]
public sealed class DownloadDiagnosticsTests
{
    [TestMethod]
    public void ObserveRemoteEndpoint_ViaProxy_ClearsRemoteIpAndSetsProxyRoute()
    {
        var diagnostics = new DownloadDiagnostics();

        diagnostics.ObserveRemoteEndpoint("93.184.216.34", null, viaProxy: false);
        Assert.AreEqual("93.184.216.34", diagnostics.GetTelemetrySnapshot().RemoteIp);
        Assert.IsFalse(diagnostics.IsViaProxy);

        diagnostics.ObserveRemoteEndpoint("127.0.0.1", "cloudflare", viaProxy: true);
        var snapshot = diagnostics.GetTelemetrySnapshot();
        Assert.IsNull(snapshot.RemoteIp);
        Assert.AreEqual("Proxy", snapshot.RouteLabel);
        Assert.AreEqual("cloudflare", snapshot.ServerOrCdnHint);
        Assert.IsTrue(diagnostics.IsViaProxy);
    }

    [TestMethod]
    public void ObserveNewConnection_AndHeaderLatency_ReportsEndToEndRttWithoutLoopbackPoisoning()
    {
        var diagnostics = new DownloadDiagnostics();

        diagnostics.ObserveNewConnection();
        diagnostics.ObserveRequestDispatched();
        Assert.AreEqual(1L, diagnostics.NewConnections);
        Assert.AreEqual(0.0, diagnostics.GetTelemetrySnapshot().RttMs);

        diagnostics.ObserveReusedHeaderLatency(128.0);
        var snapshot = diagnostics.GetTelemetrySnapshot();
        Assert.AreEqual(128.0, snapshot.RttMs, 0.01);
        Assert.AreEqual(0.0, snapshot.JitterMs);
    }
}
