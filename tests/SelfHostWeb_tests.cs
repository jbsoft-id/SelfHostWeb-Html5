using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Text;
using NUnit.Framework;

namespace jbSoft.Reusable.Tests
{
  public class TestableHttpServer : HttpServer
  {
    public bool TryWaitIsListeningState(bool target)
    {
      bool current = IsListening;

      for (int waitCount = 1; waitCount < 10; waitCount++)
      {
        SelfHostWebLog.WriteLine($"TryWaitIsListeningState {waitCount} target: {target} current: {current} {waitCount}...");
        if (current == target)
        {
          break;
        }
        Thread.Sleep(100);
        current = IsListening;
      }

      return current == target;
    }

    public TestableHttpServer(int port = 0) : base(port) { }

    public CancellationTokenSource CancellationTokenSource { get; private set; } = new();

    public bool HasStartBrowserInitiated { get; private set; } = false;

    protected override void StartBrowser(string listenOn)
    {
      HasStartBrowserInitiated = true;
    }
  }



  [HttpUri("/simple")]
  public class Simple : HttpOperation
  {
    public override Task<int> Process()
    {
      Content = "Simple response.";
      return base.Process();
    }
  }


  [HttpUri("/redirected")]
  public class Resdirected : HttpOperation
  {
    public override Task<int> Process()
    {
      throw new HttpRedirectException("/simple", statusCode: 307);
    }
  }


  [HttpUri("/echo")]
  public class EchoApi : HttpOperation
  {
    public override Task<int> Process()
    {
      Content = $"I heard {GetRequestBody()}";
      return base.Process();
    }
  }


  [HttpUri("/brokentransaction")]
  public class MissingResource : HttpOperation
  {
    public override Task<int> Process()
    {
      throw new Exception("Transaction exception.");
    }
  }


  [HttpUri("/brokenstreamer")]
  public class BrokenStreamer : HttpOperation, IHttpStream
  {
    public override Task<int> Process()
    {
      throw new Exception("Stream exception.");
    }
  }


  [HttpUri("/streamer")]
  public class Streamer : HttpOperation, IHttpStream
  {
    public override Task<int> Process()
    {
      var response = Context.Response;
      List<string> alphabet = ["Alpha", "Bravo", "Charlie", "Delta"];

      alphabet.ForEach(async letter =>
      {
        byte[] buffer = Encoding.UTF8.GetBytes($"data: {letter}\n\n");
        response.OutputStream.Write(buffer, 0, buffer.Length);
        response.OutputStream.Flush();
        await Task.Delay(100);
      });

      return base.Process();
    }
  }


  [HttpUri("/clockstreamer")]
  public class ClockStreamer : HttpOperation, IHttpStream
  {
    public override async Task<int> Process()
    {
      var response = Context.Response;

      while (true)
      {
        byte[] buffer = Encoding.UTF8.GetBytes($"data: {DateTime.Now:HH:mm:ss}\n\n");
        response.OutputStream.Write(buffer, 0, buffer.Length);
        response.OutputStream.Flush();

        await Task.Delay(1000);
      }
    }
  }


  [TestFixture]
  class HttpServerTests
  {
    private TestableHttpServer? _httpServer = null;
    private HttpClient _client = new();


    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
      // Uncomment for additional output while debugging.
      // SelfHostWebLog.WriteLine = Console.WriteLine;
    }

    [TearDown]
    public void TearDown()
    {
      if (_httpServer != null && _httpServer.IsListening)
      {
        _httpServer.CancellationTokenSource.Cancel();
        var stoppedListening = _httpServer.TryWaitIsListeningState(false);
        _httpServer = null;
        Debug.Assert(stoppedListening);
      }
    }

    [Test]
    public void Start_ConstructedWithInvalidPort_ThrowsHttpListenerException()
    {
      // Arrange
      _httpServer = new TestableHttpServer(65536);

      // Act & Assert
      Assert.That(() => _httpServer.Start(_httpServer.CancellationTokenSource),
                  Throws.InstanceOf<HttpListenerException>());
    }


    [Test]
    public void Start_ValidPort_HandlesRequest()
    {
      // Arrange
      _httpServer = new TestableHttpServer(65535);

      // Act
      Task.Run(() => _httpServer.Start(_httpServer.CancellationTokenSource));

      // Assert
      Assert.Multiple(async () =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(true), Is.True);
        Assert.That(_httpServer.Port, Is.EqualTo(65535));
        Assert.That(_httpServer.ListenOn, Is.EqualTo("http://localhost:65535/"));

        var response = await _client.PostAsync("http://localhost:65535/echo", new StringContent("Hello?"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var stringResponse = await response.Content.ReadAsStringAsync();
        Assert.That(stringResponse, Is.EqualTo("I heard Hello?"));
      });
    }


    [Test]
    public void Start_EphemeralPort_HandlesRequest()
    {
      // Arrange
      _httpServer = new TestableHttpServer();

      // Act
      Task.Run(() => _httpServer.Start(_httpServer.CancellationTokenSource));

      // Assert
      Assert.Multiple(async () =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(true), Is.True);
        Assert.That(_httpServer.Port, Is.GreaterThanOrEqualTo(1).And.LessThanOrEqualTo(65535));
        Assert.That(_httpServer.ListenOn, Is.EqualTo($"http://localhost:{_httpServer.Port}/"));

        var response = await _client.PostAsync($"http://localhost:{_httpServer.Port}/echo", new StringContent("Hello?"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var stringResponse = await response.Content.ReadAsStringAsync();
        Assert.That(stringResponse, Is.EqualTo("I heard Hello?"));
      });
    }


    [Test]
    public void Start_StartBrowserDefaulted_StartBrowserIsNotInitiated()
    {
      // Arrange
      _httpServer = new TestableHttpServer(7000);

      // Act
      Task.Run(() => _httpServer.Start(_httpServer.CancellationTokenSource));

      // Assert
      Assert.Multiple(() =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(true), Is.True);
        Assert.That(_httpServer.Port, Is.EqualTo(7000));
        Assert.That(_httpServer.ListenOn, Is.EqualTo("http://localhost:7000/"));
        Assert.That(_httpServer.HasStartBrowserInitiated, Is.False);
      });
    }


    [Test]
    public void Start_StartBrowserFalse_StartBrowserIsNotInitiated()
    {
      // Arrange
      _httpServer = new TestableHttpServer(7000);

      // Act
      Task.Run(() => _httpServer.Start(_httpServer.CancellationTokenSource, false));

      // Assert
      Assert.Multiple(() =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(true), Is.True);
        Assert.That(_httpServer.Port, Is.EqualTo(7000));
        Assert.That(_httpServer.ListenOn, Is.EqualTo("http://localhost:7000/"));
        Assert.That(_httpServer.HasStartBrowserInitiated, Is.False);
      });
    }


    [Test]
    public void Start_StartBrowserTrue_StartBrowserIsInitiated()
    {
      // Arrange
      _httpServer = new TestableHttpServer(7000);

      // Act
      Task.Run(() => _httpServer.Start(_httpServer.CancellationTokenSource, true));

      // Assert
      Assert.Multiple(() =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(true), Is.True);
        Assert.That(_httpServer.Port, Is.EqualTo(7000));
        Assert.That(_httpServer.ListenOn, Is.EqualTo("http://localhost:7000/"));
        Assert.That(_httpServer.HasStartBrowserInitiated, Is.True);
      });
    }


    [Test]
    public void CancelToken_WhileListening_StopsListening()
    {
      // Arrange
      var opExitCode = -99;
      _httpServer = new TestableHttpServer(7000);
      Task.Run(async () => opExitCode = await _httpServer.Start(_httpServer.CancellationTokenSource));
      Assume.That(_httpServer.TryWaitIsListeningState(true), Is.True);

      // Act
      _httpServer.CancellationTokenSource.Cancel();

      // Assert
      Assert.Multiple(() =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(false), Is.True);
        Assert.That(async () => await _client.PostAsync("http://localhost:7000/echo", new StringContent("Hello?")),
                    Throws.InstanceOf<HttpRequestException>());
        Assert.That(opExitCode, Is.EqualTo(0));
      });
    }


    [Test]
    public void OperationInvoked_Shutdown_StopsListening()
    {
      // Arrange
      var opExitCode = 0;
      _httpServer = new TestableHttpServer(7000);
      Task.Run(async () => opExitCode = await _httpServer.Start(_httpServer.CancellationTokenSource));
      Assume.That(_httpServer.TryWaitIsListeningState(true), Is.True);

      // Act
      Task.Run(async () => await _client.GetAsync("http://localhost:7000/shutdown"));

      // Assert
      Assert.Multiple(() =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(false), Is.True);
        Assert.That(async () => await _client.PostAsync("http://localhost:7000/echo", new StringContent("Hello?")),
                    Throws.InstanceOf<HttpRequestException>());
        Assert.That(opExitCode, Is.EqualTo(-1));
      });
    }


    [Test]
    public void OperationInvoked_NonexistentUrl_Returns404()
    {
      // Arrange
      _httpServer = new TestableHttpServer(7000);

      // Act
      Task.Run(() => _httpServer.Start(_httpServer.CancellationTokenSource));

      // Assert
      Assert.Multiple(async () =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(true), Is.True);

        var response = await _client.PostAsync($"http://localhost:7000/nonexistent", content: null);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        var stringResponse = await response.Content.ReadAsStringAsync();
        Assert.That(stringResponse, Is.EqualTo(
          "<html><body><h1>404 Error</h1><p>The requested URL /nonexistent was not found!</p></body></html>"));
      });
    }


    [Test]
    public void OperationInvoked_TransactionThrowsException_Returns500()
    {
      // Arrange
      _httpServer = new TestableHttpServer(7000);

      // Act
      Task.Run(() => _httpServer.Start(_httpServer.CancellationTokenSource));

      // Assert
      Assert.Multiple(async () =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(true), Is.True);

        var response = await _client.PostAsync($"http://localhost:7000/brokentransaction", content: null);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
        var stringResponse = await response.Content.ReadAsStringAsync();
        Assert.That(stringResponse, Contains.Substring("Transaction exception."));
      });
    }


    [Test]
    public void OperationInvoked_Stream_SendsStream()
    {
      // Arrange
      List<string> expected = ["Alpha", "Bravo", "Charlie", "Delta"];
      List<string> actual = [];
      _httpServer = new TestableHttpServer(7000);

      // Act
      Task.Run(() => _httpServer.Start(_httpServer.CancellationTokenSource));

      // Assert
      Assert.Multiple(async () =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(true), Is.True);

        using var stream = await _client.GetStreamAsync("http://localhost:7000/streamer");
        await foreach (SseItem<string> item in SseParser.Create(stream).EnumerateAsync())
        {
          actual.Add(item.Data);
        }
        Assert.That(actual, Is.EquivalentTo(expected));
      });
    }
    

    [Test]
    public void OperationInvoked_StreamThrowsException_Returns500()
    {
      // Arrange
      _httpServer = new TestableHttpServer(7000);

      // Act
      Task.Run(() => _httpServer.Start(_httpServer.CancellationTokenSource));

      // Assert
      Assert.Multiple(() =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(true), Is.True);
        Assert.That(async () => await _client.GetStreamAsync("http://localhost:7000/brokenstreamer"),
                    Throws.InstanceOf<HttpRequestException>().With.Property("StatusCode").EqualTo(HttpStatusCode.InternalServerError));
      });
    }


    [Test]
    public void OperationInvoked_Heartbeat_CorrectResponseReceived()
    {
      // Arrange
      _httpServer = new TestableHttpServer(7000);

      // Act
      Task.Run(() => _httpServer.Start(_httpServer.CancellationTokenSource));

      // Assert
      Assert.Multiple(async () =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(true), Is.True);

        // Prevent HttpClient from timing out on long-lived streams
        using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:7000/heartbeat?limit=2");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync();

        // Pass the token into EnumerateAsync
        await foreach (SseItem<string> item in SseParser.Create(stream).EnumerateAsync())
        {
          TestContext.Progress.WriteLine($"Event: {item.EventType} | Data: {item.Data}");
          Assert.That(item.Data, Is.EqualTo("heartbeat"));
        }
      });
    }
  
  
    [Test]
    public void OperationInvoked_Redirect_CorrectResponseReceived()
    {
      // Request one resource that redirects the client to another "/simple" resource.  Make sure that   
      // response is what is received.

      // Arrange
      _httpServer = new TestableHttpServer(65535);

      // Act
      Task.Run(() => _httpServer.Start(_httpServer.CancellationTokenSource));

      // Assert
      Assert.Multiple(async () =>
      {
        var response = await _client.GetAsync("http://localhost:65535/redirected");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var stringResponse = await response.Content.ReadAsStringAsync();
        Assert.That(stringResponse, Is.EqualTo("Simple response."));
      });
    }


    [Test]
    public void CatchAllOperationType_SetToInvalidType_ThrowExceptionWithMessage()
    {
      // Arrange
      _httpServer = new TestableHttpServer(7000);

      // Act & Assert
      Assert.That(() => _httpServer.CatchAllOperationType = typeof(HttpServer),
                  Throws.TypeOf<Exception>().With.Message.EqualTo("Value must be assignable to HttpOperation."));
    }

    [Test]
    public void OperationInvoked_NonexistentUrlWithCatchAllSet_ReturnsExpected()
    {
      // Arrange
      _httpServer = new TestableHttpServer(7000);

      // Act
      Task.Run(() => _httpServer.Start(_httpServer.CancellationTokenSource));

      _httpServer.CatchAllOperationType = typeof(Simple);

      // Assert
      Assert.Multiple(async () =>
      {
        Assert.That(_httpServer.TryWaitIsListeningState(true), Is.True);

        var response = await _client.GetAsync($"http://localhost:7000/nonexistent");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var stringResponse = await response.Content.ReadAsStringAsync();
        Assert.That(stringResponse, Is.EqualTo("Simple response."));
      });
    }
  }
}
