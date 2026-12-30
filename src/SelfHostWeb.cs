/**********************************************************************************************************************
** Copyright (c) 2025-2026 jbSoft
**
The SelfHostWeb software contained herein implements a flexible WEB server that can be easily embedded within a C# 
application and is simple to use.  The intent is to provide a platform independant means to add a GUI to an 
application.  Being aquainted with WinForms and WPF for Windows application development, I was reluctant to invest 
the time and effort to learn yet another GUI framework that may or may not be well supported, free, and most 
importantly truely cross-platform.  Already being somewhat proficient with HTML5/Javascript and knowing their 
ability to create cross-platform GUIs, all that was needed is the ability to serve these technologies from a C# 
application.  Thus, SelfHostWeb was born.

Before getting into the details, I want to acknowledge that I have broken one of the biggest "rules" of "good" 
software design being the 'One class per file' rule.  And depending on your persuasion, probably others.  We are 
all intitled to our opinions.  If you choose not to use this software because of this or any other reason, you 
won't offend me.  If you choose to completely reformat/restyle/rewrite this software, you won't offend me.  Just 
don't critisize me for my opinion.  Its mine.  (And even if you do, you won't offend me.  I just don't care. :o )

USAGE
Note that each class below has been documented.  So in an effort not to duplicate that documentation, only an 
architectural overview will be given here.

To get a basic system up and running you will need to create an instance of the HttpServer class and call its 
Start() method.  That's it.

Okay, a little more information might be helpful.  There is an optional parameter for the HttpServer constuctor
that defaults to zero, which means that the server should determine the port to use.  This also will cause the 
server to open the default browser to the base URL for the server (e.g. http://localhost:nnnnn/) when Start() is 
called.  This is helpful since the user won't know the port number unless it is somehow conveyed to them.

If a port number is passed to the constructor and it is available, the browser won't be automatically started
when the Start method is invoked unless the optional startBrowser parameter is passed in and set to true. 
However, since the port number is known, the URL is also known to the user.

Another option is to override the StartBrowser() method to launch a client application other than the default 
browser or to pass special start parameters to the browser.

The server can be shutdown in two ways: 1) The Start() method has a CancelationTokenSource parameter which can be
used to stop the HttpServer as part of standard process termination, or 2) the client can cause the process to 
terminate by invoking the /shutdown URL as noted below.

Three URLs are supported by out of the box.
  * /favicon.ico -  Commonly requested by modern browsers, this will work *if* a favicon.ico file is included in 
                    the project as an embedded resource.

                    Adding the following to the .csproj file will embed all files in the Resource folder into the assembly.

                    <ItemGroup>
                      <EmbeddedResource Include="Resources/*" />
                    </ItemGroup>

  * /resource/* -   This URL provides access to any embedded resource files in the assembly.  This can be handy for 
                    accessing files like javascript libraries, style sheets, and images.  Supported extensions 
                    include:(.js, .css, .ico, .png)

  * /shutdown -     This URL will cause the web server to shutdown and return execution to the part of the application
                    that called the Start() method.

  * /restart -      This URL works like the /shutdown URL with the addition of the response page starting to listen 
                    for a 'heartbeat' server sent event.  When the server starts back up and is able to send the event,
                    the restart web page automatically redirects back to the page that referred to the restart.
                    This can be helpful during development when used with a script that loops over building and running
                    the application.

  * /heartbeat -    This URL sends the heartbeat server sent event message used by the /restart page to know when the
                    server is back running.

In addition, it will be necessary to declare additional subclasses of HttpOperation in order for the server instance 
to do anything useful.  See the class documentation for HttpOperation for details.
**********************************************************************************************************************/

#nullable enable

using System.Collections.Specialized;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;

namespace jbSoft.Reusable
{
  /// <summary>
  /// Provides a method for being able to redirect logged information for the SelfHostWeb code.
  /// By default log entries are disregarded, but by setting the WriteLine property, log entries can 
  /// be written to alternate locations.
  /// </summary>
  public static class SelfHostWebLog
  {
    /// <summary>
    /// Gets or sets an action that accepts a single string parameter that is the log entry to 
    /// record.  Defauls to doing nothing.  For initial development setting this to Console.WriteLine can be helpful.
    /// </summary>
    public static Action<string> WriteLine { get; set; } = (msg) => { };
  }


  /// <summary>
  /// A container for holding placeholder names and their associated values.
  /// Note, the placeholder names are case-insensitive.
  /// </summary>
  public class PlaceholderValues : Dictionary<string, string>
  {
    public PlaceholderValues() : base(StringComparer.OrdinalIgnoreCase)
    { }

    /// <summary>
    /// Converts the value of this instance to a string. 
    /// </summary>
    /// <returns>A string whose value is the same as this instance.</returns>
    public override string ToString()
    {
      var result = new StringBuilder("{");
      var cnt = 0;

      foreach (var item in this)
      {
        if (cnt++ > 0)
        {
          result.Append(", ");
        }

        result.Append($"{item.Key}=>'{item.Value}'");
      }

      return result.Append('}').ToString();
    }
  }


  /// <summary>
  /// Represents the self-hosted HttpServer that will listen on http://localhost:{port} where port is 
  /// provided upon construction.  Then calling Start() will cause the server to start listening for 
  /// client requests.
  /// </summary>
  public class HttpServer
  {
    private List<(Regex uriRegex, Type httpOp)> _httpOperations = [];

    public Type? CatchAllOperationType
    {
      get { return _CatchAllOperationType; }
      set
      {
        if ( value != null && !value.IsAssignableTo(typeof(HttpOperation)) )
        {
          throw new Exception("Value must be assignable to HttpOperation.");
        }
        _CatchAllOperationType = value;
      }
    }
    private Type? _CatchAllOperationType = null;

    /// <summary>
    /// Gets an indication of whether the HttpServer is listening for requests.
    /// </summary>
    public bool IsListening { get; private set; } = false;

    /// <summary>
    /// Gets the port on which the HttpServer is listening.
    /// </summary>
    public int Port { get; private set; } = 0;

    /// <summary>
    /// Gets the base URL on which the HttpServer is listening.
    /// </summary>
    public string ListenOn { get; private set; } = string.Empty;


    private int _exitCode { get; set; } = 0;

    /// <summary>
    /// Constructs an instance and discovers subclasses of HttpOperation and the HttpUris they are 
    /// decorated with in order to know what URL resources are supported.
    /// </summary>
    /// <param name="port">[Optional] The TCP port to listen on.  The default value causes the server to find an
    /// available port.</param>
    public HttpServer(int port = 0)
    {
      Port = port;

      // Get all types from the current assembly
      Assembly currentAssembly = Assembly.GetExecutingAssembly();

      // Find all classes that inherit from base class HttpOperation.
      var derivedClasses = currentAssembly.GetTypes().Where(type => !type.IsAbstract &&
                                                            type.IsSubclassOf(typeof(HttpOperation))
                                                            // The following line will exclude all but the default HttpOperation types.
                                                            //&& type.FullName.StartsWith("jbSoft.Reusable.")
                                                           );

      SelfHostWebLog.WriteLine("Classes inheriting from HttpOperation:");
      foreach (Type type in derivedClasses)
      {
        var first = true;

        foreach (var attr in type.GetCustomAttributes<HttpUriAttribute>())
        {
          if (first)
          {
            SelfHostWebLog.WriteLine($"- {type.Name} - {type.FullName}");
            first = false;
          }

          if( attr.CatchAll )
          {
            CatchAllOperationType = type;
          }
          else
          {
            SelfHostWebLog.WriteLine($"  > {attr.Uri}");
          
            _httpOperations.Add((new Regex($"^{attr.Uri}$"), type));
          }
        }
      }
    }


    /// <summary>
    /// Start running the Http Server.
    /// </summary>
    /// <param name="cancellationTokenSource">Provides a means of stopping the HttpServer as part of standard
    /// process termination.
    /// </param>
    /// <param name="startBrowser">[Optional] Indicates whether or not to force a start of the default browser at the URL 
    /// that this server is listening.  Note, that if the port number (optional constructor parameter) is left at zero the
    /// browser will be started regardless of this parameter value.  The protected StartBrowser() method can be overridden
    /// to launch a client application other than the default browser or to pass special start parameters to the browser.
    /// </param>
    /// <returns>
    /// Zero unless the last HttpOperation.Process invokation returns a non-zero value which becomes the return value of this method.
    /// </returns>

    public Task<int> Start(CancellationTokenSource cancellationTokenSource, bool startBrowser = false)
    {
      using (var listener = new HttpListener())
      {
        cancellationTokenSource.Token.Register(() =>
        {
          StopListening(listener);
          SelfHostWebLog.WriteLine("Listener stopped by CancellationTokenSource");
        });

        var strtBrwsr = startBrowser;

        if (Port == 0)
        {
          Port = GetAvailableTcpPort();

          strtBrwsr = true;
        }

        ListenOn = $"http://localhost:{Port}/";

        try
        {
          listener.Prefixes.Add(ListenOn);
          listener.Start();
          IsListening = true;
          SelfHostWebLog.WriteLine($"Listening on {ListenOn}");
        }
        catch (Exception ex)
        {
          SelfHostWebLog.WriteLine($"Failed to start listener: {ex}");
          throw;
        }

        if (strtBrwsr)
        {
          StartBrowser(ListenOn);
        }

        while (IsListening)
        {
          try
          {
            IAsyncResult result = listener.BeginGetContext(new AsyncCallback(ListenerCallback), listener);
            result.AsyncWaitHandle.WaitOne();
          }
          catch (Exception e) when (e is ObjectDisposedException || e is HttpListenerException)
          {
            // Forgive exception caused by threads being released from thread pool when 
            // the HttpListener is closed.
          }
        }

        listener.Close();
        SelfHostWebLog.WriteLine($"Listener closed");
      }

      return Task.FromResult(_exitCode);
    }


    private async void ListenerCallback(IAsyncResult result)
    {
      Debug.Assert(result.AsyncState != null);

      HttpListenerContext? context = null;
      int operationExitCode = 0;
      string? absPath = string.Empty;
      HttpListener listener = (HttpListener)result.AsyncState;

      try
      {
        // Call EndGetContext to complete the asynchronous operation.
        context = listener.EndGetContext(result);
      }
      catch (Exception e) when (e is ObjectDisposedException || e is HttpListenerException)
      {
        // Forgive exception caused by threads being released from thread pool when 
        // the HttpListener is closed.
      }

      if (IsListening && context != null)
      {
        HttpListenerRequest request = context.Request;
        absPath = request.Url?.AbsolutePath;

        SelfHostWebLog.WriteLine($"REQUEST: {request.HttpMethod} - {absPath}");

        HttpListenerResponse response = context.Response;

        if (!string.IsNullOrWhiteSpace(absPath))
        {
          var httpOperation = FetchHttpOperation(absPath, context);
          if (httpOperation != null)
          {
            if (httpOperation is IHttpStream)
            {
              SelfHostWebLog.WriteLine($"Found streaming HttpOperation: {httpOperation.GetType().Name}");
              await InvokeHttpStream(httpOperation);
            }
            else
            {
              SelfHostWebLog.WriteLine($"Found transactional HttpOperation: {httpOperation.GetType().Name}");
              operationExitCode = await InvokeHttpOperation(httpOperation);
            }
          }
          else
          {
            // Report URL not found.
            var additionalInfo = absPath != "/" ? "" : @"<p>You will need to create a subclass of HttpOperation and 
              decorate it will one or more HttpUri attributes in order to be able to handle web requests.</p>";
            var responseString = $"<html><body><h1>404 Error</h1><p>The requested URL {absPath} was not found!</p>{additionalInfo}</body></html>";
            byte[] buffer = Encoding.UTF8.GetBytes(responseString);

            response.StatusCode = 404;
            response.ContentType = "text/html";
            response.ContentLength64 = buffer.Length;
            response.OutputStream.Write(buffer, 0, buffer.Length);
          }
        }
        response.Close();
      }

      if (operationExitCode != 0)
      {
        _exitCode = operationExitCode;
        StopListening(listener);
        SelfHostWebLog.WriteLine($"Listener stopped by client invoking {absPath}");
      }
    }


    private async Task<int> InvokeHttpOperation(HttpOperation httpOp)
    {
      int invocationResult = 0;
      HttpListenerResponse response = httpOp.Response;

      try
      {
        invocationResult = await httpOp.Process();
        response.StatusCode = httpOp.StatusCode;
        response.ContentType = httpOp.ContentType;
        response.ContentLength64 = httpOp.OutputBuffer.Length;
        response.OutputStream.Write(httpOp.OutputBuffer, 0, httpOp.OutputBuffer.Length);
      }
      catch (HttpRedirectException ex)
      {
        response.StatusCode = ex.StatusCode;
        response.AddHeader("Location", ex.Url);
        response.ContentLength64 = 0;
      }
      catch (Exception ex)
      {
        SelfHostWebLog.WriteLine($"HttpOperation exception PATH: {httpOp.AbsolutePath} MESSAGE: {ex.Message}");
        string responseString = $@"<html>
                <body>
                  <h1>500 Internal Server Error</h1>
                  <p>Processing the requested URL {httpOp.AbsolutePath} was not successful.</p>
                  <pre>{ex}</pre>
                </body>
              </html>";
        byte[] buffer = Encoding.UTF8.GetBytes(responseString);

        response.StatusCode = 500;
        response.ContentType = "text/html";
        response.ContentLength64 = buffer.Length;
        response.OutputStream.Write(buffer, 0, buffer.Length);
      }

      return invocationResult;
    }


    private async Task InvokeHttpStream(HttpOperation httpStream)
    {
      HttpListenerResponse response = httpStream.Response;

      try
      {
        response.AddHeader("Content-Type", "text/event-stream");
        response.AddHeader("Cache-Control", "no-cache");
        response.AddHeader("Access-Control-Allow-Origin", "*");
        response.KeepAlive = true;

        await httpStream.Process();
      }
      catch (Exception ex)
      {
        SelfHostWebLog.WriteLine($"HttpStream exception PATH: {httpStream.AbsolutePath} MESSAGE: {ex.Message}");
        response.StatusCode = 500;
      }
    }


    /// <summary>
    /// Creates an instance of the HttpOperation sub-class that supports the given URI, populates its
    /// properties if appropriate, and returns it.
    /// </summary>
    /// <param name="uri">The URI that is being requested.</param>
    /// <param name="context">Contextual information provided by the HttpServer regarding the client request as well 
    /// as provides a means for returning a response.</param>
    /// <returns>
    /// An instance of the HttpOperation sub-class that supports the given URI if one exists; null otherwise.
    /// </returns>
    /// <exception cref="MissingMemberException">
    /// Thrown if the URI has parameters specified for which there is no matching property.
    /// </exception>
    private HttpOperation? FetchHttpOperation(string uri, HttpListenerContext context)
    {
      HttpOperation? operation = null;

      foreach (var item in _httpOperations)
      {
        var match = item.uriRegex.Match(uri);

        if (match.Success)
        {
          operation = Activator.CreateInstance(item.httpOp) as HttpOperation;

          if (operation != null)
          {
            operation.Context = context;

            foreach (var grpName in item.uriRegex.GetGroupNames().Skip(1))
            {
              SelfHostWebLog.WriteLine($"Group[{grpName}] = {match.Groups[grpName]}");

              var propertyInfo = item.httpOp.GetProperty(grpName);

              if (propertyInfo != null)
              {
                propertyInfo.SetValue(operation, match.Groups[grpName].Value, null);
              }
              else
              {
                throw new MissingMemberException(item.httpOp.Name, grpName);
              }
            }
          }

          break;
        }
      }

      if( operation == null && CatchAllOperationType != null )
      {
        operation = Activator.CreateInstance(CatchAllOperationType) as HttpOperation;
        if( operation != null )
        {
          SelfHostWebLog.WriteLine($"Falling back to the CatchAll operation {CatchAllOperationType.Name}.");
          operation.Context = context;
        }
      }

      return operation;
    }


    private static int GetAvailableTcpPort()
    {
      Socket tmpSocket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
      try
      {
        tmpSocket.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        if (tmpSocket.LocalEndPoint is IPEndPoint endPoint)
        {
          return endPoint.Port;
        }

        throw new Exception();
      }
      finally
      {
        // Ensure the socket is closed to free the port
        tmpSocket.Close();
      }
    }


    /// <summary>
    /// Opens the default browser to the base URL for the server when Start() is called.  This method
    /// can be overridden to launch a client application other than the default browser or to pass special
    /// start parameters to the browser.
    /// </summary>
    /// <param name="listenOn">The base URL on which the HttpServer is listening.</param>
    protected virtual void StartBrowser(string listenOn)
    {
      try
      {
        Process.Start(new ProcessStartInfo { FileName = listenOn, UseShellExecute = true });
      }
      catch (Exception ex)
      {
        SelfHostWebLog.WriteLine($"Failed to start browser: {ex.Message}");
      }
    }


    private void StopListening(HttpListener listener)
    {
      if (IsListening)
      {
        listener.Stop();
        IsListening = false;
        Port = 0;
        ListenOn = string.Empty;
      }
    }
  }



  /// <summary>
  /// Specifies the URI that the class will respond to.  The URI string may contain a Regex with named groups.
  /// If so the class must contain a public string property whose value will be set to that part of the URL.
  /// </summary>
  /// <remarks>
  /// The URI should start with a '/'.  If not, one will be added for you.
  /// </remarks>
  /// <example>
  ///   [HttpUri("/rest.api")]
  ///   [HttpUri(@"/rest.api/item/(?&lt;Id&gt;\d+)")]
  /// </example>
  [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = true)]
  public class HttpUriAttribute : Attribute
  {
    private static bool _oneCatchAll = false;

    /// <summary>
    /// Gets the URI for this attribute.
    /// </summary>
    public string Uri { get; private set; }

    /// <summary>
    /// Gets and indication of weather or not this is a catch all, meaning the decorated HttpOpearion 
    /// should be used for requests that do not have another match.
    /// </summary>
    public bool CatchAll { get; private set; } = false;


    /// <summary>
    /// Constructor.
    /// </summary>
    /// <param name="uri">The URI for this attribute.</param>
    public HttpUriAttribute(string uri)
    {
      uri = uri.Trim();

      if (string.IsNullOrEmpty(uri))
      {
        uri = "/";
      }
      else if (uri[0] != '/')
      {
        uri = "/" + uri;
      }

      Uri = uri;
    }

    /// <summary>
    /// Constructor.
    /// </summary>
    /// <param name="catchAll">a true value indicates the decorated HttpOperation should be used for requests
    /// that do not have another matching operation.</param>
    public HttpUriAttribute(bool catchAll)
    {
      Uri = "";

      if( !_oneCatchAll )
      {
        CatchAll = catchAll;
        _oneCatchAll = true;
      }
      else
      {
        Environment.FailFast("Only one HttpOperation can be decorated with the Catch All HttpUri attribute.");
      }
    }
  }


  /// <summary>
  /// A base class for objects that handle http requests and generate responses.
  /// </summary>
  /// <remarks>
  /// 1.  The sub-class must be decorated with one or more HttpUri attributes that specify which 
  ///     URLs will invoke it.
  /// 2.  Subclasses can be decorated with the IHttpStream marker interface for streaming operations
  ///     such as SSE servers.
  /// </remarks>
  public abstract class HttpOperation
  {
    private byte[] _outputBuffer = [];
    public string[]? QueryStringKeys { get; private set; } = null;

    public HttpListenerRequest Request { get { return Context.Request; } }
    public HttpListenerResponse Response { get { return Context.Response; } }

    /// <summary>
    /// Gets a value indicating if the request has a query string.
    /// </summary>
    protected bool HasQueryString { get { return (Request.QueryString?.Count ?? 0) > 0; } }

    /// <summary>
    /// Gets a value indicating if the request has body data.
    /// </summary>
    protected bool HasRequestBody { get { return Request.HasEntityBody; } }

    /// <summary>
    /// Gets or sets the HTTP Listener Context that was created by the Server when the client request was made.
    /// </summary>
    public required HttpListenerContext Context
    {
      get { return _Context; }
      set
      {
        _Context = value;

        if (HasQueryString)
        {
          var a = Request.QueryString.GetValues(null) ?? [];
          var b = Request.QueryString.AllKeys.Where(k => !string.IsNullOrWhiteSpace(k)) ?? [];

#pragma warning disable CS8601 // Possible null reference assignment.
          // Combine the a and b arrays into a single new array.
          QueryStringKeys = [.. a, .. b];
#pragma warning restore CS8601 // Possible null reference assignment.
        }
      }
    }
    public required HttpListenerContext _Context;

    /// <summary>
    /// The HTTP Method used by the client to make the request.
    /// </summary>
    public string HttpMethod { get { return Request.HttpMethod; } }

    /// <summary>
    /// Gets or sets the status code of the response.  Defaults to 200.  (aka. Success)
    /// </summary>
    public int StatusCode { get; set; } = 200;

    /// <summary>
    /// Gets or sets the content type of the response.  Defaults to "text/html"
    /// </summary>
    /// <remarks>
    /// Other common types are application/json, image/x-icon, and image/png.  But use what ever is appropriate.
    /// </remarks>
    public string ContentType { get; set; } = "text/html";

    /// <summary>
    /// Gets the absolute path of url that initiated this operation.
    /// </summary>
    public string AbsolutePath { get { return Request.Url?.AbsolutePath ?? ""; } }

    /// <summary>
    /// Gets or sets the content of the response.  This is useful when the response is a string such as HTML or Json data.
    /// </summary>
    /// <remarks>
    /// Note, this property is not compatible with LoadContentFromResource().  The last invokation will overwrite 
    /// any preceeding value.
    /// </remarks>
    public string Content
    {
      get { return _Content; }
      set
      {
        _Content = value;
        _outputBuffer = Encoding.UTF8.GetBytes(_Content);
      }
    }
    private string _Content = "";

    /// <summary>
    /// Gets the response content as a byte array, which is needed by the server when sending the response.
    /// </summary>
    public byte[] OutputBuffer { get { return _outputBuffer; } }


    /// <summary>
    /// Process any request data and generate a response.
    /// </summary>
    /// <returns>
    /// Zero (0) indicating the server should continue running; Non-zero indicating the server should shutdown after this operation.
    /// </returns>
    public virtual Task<int> Process()
    {
      return Task.FromResult(0);
    }


    /// <summary>
    /// Loads binary content from an embedded resource and sets an appropriate ContentType.
    /// </summary>
    /// <param name="name">The resource name.</param>
    /// <remarks>
    /// Note, this method is not compatible with the Content propery.  The last invokation will overwrite 
    /// any preceeding value.
    /// </remarks>
    protected void LoadContentFromResource(string name)
    {
      var extention = Path.GetExtension(name);

      //SelfHostWebLog.WriteLine($"LoadContentFromResource extention: {extention}");
      // Adding the following two headers to attempt to allow the browser to cache these "static (ie. they are embedded at compile time
      // and cannot be changed at runtime)" resources.
      //
      // This is how it is supposed to work.
      // Server Response: The server serves the resource with an ETag header containing its unique signature (e.g., ETag: "xyz123").
      //                  The browser caches both the file and the ETag.
      // Subsequent Request: When the client needs the resource again, it sends a conditional request containing the stored ETag in 
      //                     an If-None-Match header (If-None-Match: "xyz123"). 
      // Server Validation: The server compares the client's ETag with the current server-side version of the resource.
      //     If unchanged: The server returns an empty 304 Not Modified status code. The client safely reuses its cached version, saving
      //                   massive amounts of bandwidth and data transfer.
      //     If changed: The server returns a 200 OK status code along with the brand-new content and a updated ETag.
      //
      // FIXME: Using the developer tools in the browser, I cannot verify this is working as expected.  The request doesn't seem to 
      // include the "ETag" header.  Look into this more.
      Response.AddHeader("Last-Modified", System.Diagnostics.Process.GetCurrentProcess().StartTime.Ticks.ToString());
      Response.AddHeader("ETag", System.Diagnostics.Process.GetCurrentProcess().StartTime.Ticks.ToString());

      switch (extention)
      {
        case ".png":
          ContentType = "image/png";
          break;

        case ".ico":
          ContentType = "image/x-icon";
          break;

        case ".js":
          ContentType = "text/javascript";
          break;

        case ".css":
          ContentType = "text/css";
          break;

        default:
          throw new Exception($"Unsupported resource type: {name}");
      }

      _outputBuffer = ReadResource(name) ?? [];
    }


    /// <summary>
    /// Loads an embedded template resource document and then replaces the template's
    /// Mustache placeholders ( eg. {{VAR}} ) with appropriate values from the given PlaceHolders collection.
    /// Note: The Mustache placeholder can optionally be inclosed in C-style comments ( eg. /*{{VAR}}*/ ) to avoid 
    /// some editors considering them syntax errors in some HTML sections, like &lt;style&gt;.
    /// </summary>
    /// <param name="name">The name of the embedded resource to load.</param>
    /// <param name="placeholders">A dictionary where the keys are placeholder names and the values are the replacement text.</param>
    /// <param name="reportMissingPlaceholders">If true, placeholders in the template document without matching keys in the dictionary
    /// will be logged and a message prepended to the document.  If false, missing placeholders are just left in the document.</param>
    /// <returns>
    /// The template document with placeholders replaced where possible.
    /// </returns>
    protected static string FetchTemplateFromResource(string name, PlaceholderValues? placeholders = null, bool reportMissingPlaceholders = true)
    {
      var template = string.Empty;

      var resource = ReadResource(name);

      if (resource != null)
      {
        template = Encoding.UTF8.GetString(resource);

        if (placeholders != null)
        {
          var matches = Regex.Matches(template, @"(?:/\*)?{{(.+)}}(?:\*/)?");

          if (matches.Count > 0)
          {
            foreach (Match match in matches)
            {
              SelfHostWebLog.WriteLine($"Match: '{match.Value}' at index {match.Index}, length {match.Length}, name {match.Groups[1].Value}");

              if (placeholders.ContainsKey(match.Groups[1].Value))
              {
                template = template.Replace(match.Value, placeholders[match.Groups[1].Value]);
              }
              else if (reportMissingPlaceholders)
              {
                SelfHostWebLog.WriteLine($"No value provided for templace place holder {match.Groups[1].Value}");
                template = $"<pre>No value provided for templace placeholder name {match.Groups[1].Value}</pre>{template}";
              }
              // else
              // {
              //   template = template.Replace(match.Value, string.Empty);
              // }
            }
          }
        }
      }

      return template;
    }


    /// <summary>
    /// Reads an embedded resource.
    /// </summary>
    /// <param name="name">The resource name.</param>
    /// <returns>
    /// The resource as a byte array.
    /// </returns>
    /// <exception cref="Exception">
    /// Thrown if resource cannot be found.
    /// </exception>
    protected static byte[] ReadResource(string name)
    {
      var resource = string.Empty;
      var buffer = new byte[0];

      // Determine path
      var assembly = Assembly.GetExecutingAssembly();

      var resourcePath = assembly.GetManifestResourceNames().SingleOrDefault(str => str.EndsWith(name));

      if (resourcePath != null)
      {
        using (var stream = assembly.GetManifestResourceStream(resourcePath))
        {
          if (stream != null)
          {
            buffer = new byte[stream.Length];
            stream.ReadExactly(buffer);
          }
        }
      }
      else
      {
        throw new Exception($"Resource '{name}' cannot be found.");
      }

      return buffer;
    }


    /// <summary>
    /// Dump the query string, if it exists, to a formatted string suitable for displaying.
    /// </summary>
    /// <returns>
    /// A string containing the dumped query string if one exists.
    /// </returns>
    protected string DumpQueryString()
    {
      var queryString = new StringBuilder();

      if (HasQueryString)
      {
        queryString.AppendLine("Query String:");
        var keysWithoutValues = Request.QueryString.GetValues(null);

        if (keysWithoutValues != null)
        {
          foreach (var key in keysWithoutValues)
          {
            queryString.AppendLine($"  Key: {key}");
          }
        }

        foreach (var key in Request.QueryString.AllKeys)
        {
          if (key != null)
          {
            queryString.Append($"  Key/Value(s): {key} = ");

            var values = Request.QueryString.GetValues(key.ToString());
            if (values != null)
            {
              queryString.AppendLine(string.Join(", ", values));
            }
            else
            {
              queryString.AppendLine("");
            }
          }
        }
      }
      else
      {
        queryString.AppendLine("No Query String");
      }

      return queryString.ToString();
    }


    /// <summary>
    /// Gets query string values for the given key name.
    /// </summary>
    /// <param name="key">The name of the query string key whose value is requested.</param>
    /// <returns>
    /// If the key exists, the value or values will be returned in a string array.
    /// If the key exists without a value (aka. a flag) an empty array is returned.
    /// If the key does not exist, a null is returned.
    /// </returns>
    protected string[]? GetQueryStringValue(string key)
    {
      string[]? values = null;

      if (HasQueryString && !string.IsNullOrWhiteSpace(key))
      {
        values = Request.QueryString.GetValues(key);

        if (values == null && QueryStringKeys != null && QueryStringKeys.Contains(key))
        {
          values = [];
        }
      }

      return values;
    }


    /// <summary>
    /// Gets the request body if one exists.  This method can only be called once as the body stream is consumed in the first call.
    /// </summary>
    /// <returns>
    /// The request body as a string if one exists; null otherwise.
    /// </returns>
    protected string? GetRequestBody()
    {
      string? body = null;

      if (HasRequestBody)
      {
        // Access the input stream containing the request body
        using (var bodyStream = Request.InputStream)
        {
          // Determine the content encoding from the request, or use UTF8 as a fallback
          var encoding = Request.ContentEncoding ?? Encoding.UTF8;

          // Use a StreamReader to read the content from the stream
          using (var reader = new StreamReader(bodyStream, encoding))
          {
            // Read the entire content of the stream into a string
            body = reader.ReadToEnd();
          }
        }
      }

      return body;
    }


    /// <summary>
    /// Fetchs the parameters that were POSTed in the request.
    /// </summary>
    /// <returns>The name value collection of parameters if there are any.  Null if the http request method is not POST.</returns>
    /// <exception cref="Html5Exception">Thrown if the ContentType is not application/x-www-form-urlencoded.</exception>
    protected NameValueCollection? FetchPostParams()
    {
      NameValueCollection? result = null;

      if( HttpMethod == "POST" )
      {
        if( Request.ContentType == "application/x-www-form-urlencoded" )
        {
          string query = HttpUtility.UrlDecode(GetRequestBody() ?? "");
          result = HttpUtility.ParseQueryString(query);
        }
        else
        {
          throw new Html5Exception($"{Request.ContentType} is currently not supported.");
        }
      }

      return result;
    }
  }


  /// <summary>
  /// A special type of exception that when thrown from an HttpOperation will cause the server to 
  /// respond to the client with a redirect response.
  /// </summary>
  public class HttpRedirectException : Exception
  {
    /// <summary>
    /// Gets or sets the response status code in the range of 300-307.
    /// </summary>
    public int StatusCode
    {
      get => _StatusCode;
      set
      {
        if( value < 300 || value > 307 )
        {
          throw new ArgumentOutOfRangeException(nameof(value), value, "StatusCode must be between 300 and 307 inclusive.");
        }
        _StatusCode = value;
      }
    }
    private int _StatusCode;

    /// <summary>
    /// Gets or sets the URL to redirect to.
    /// </summary>
    public string Url { get; set; }

    /// <summary>
    /// Constructor.
    /// </summary>
    /// <param name="url">The url to redirect to.</param>
    /// <param name="statusCode">The response status code in the range of 300-307.</param>
    public HttpRedirectException(string url, int statusCode=301)
    {
      Url = url;
      StatusCode = statusCode;
    }
  }


  /// <summary>
  /// A marker interface for HttpOperations that are streaming operations such as SSE servers.
  /// </summary>
  public interface IHttpStream { }


  /// <summary>
  /// Handles a favicon request.
  /// </summary>
  [HttpUri("/favicon.ico")]
  public class Favicon : HttpOperation
  {
    public override Task<int> Process()
    {
      LoadContentFromResource("favicon.ico");

      return base.Process();
    }
  }


  /// <summary>
  /// Handles requests for files that have been embedded as resources.
  /// This Can be handy for things like javascript files and style sheets, as well as other things.
  /// </summary>
  [HttpUri("/resource/(?<File>.+)$")]
  public class Resource : HttpOperation
  {
    public string File {get; set;} = "";

    public override Task<int> Process()
    {
      LoadContentFromResource(File);

      return base.Process();
    }
  } 


  /// <summary>
  /// Handles a shutdown request and terminates the server.
  /// </summary>
  [HttpUri("/shutdown")]
  public class Shutdown : HttpOperation
  {
    public override Task<int> Process()
    {
      Content = "<!doctype html><html><body><h1>Shutting Down</h1><p>Server shutdown was requested.</p><p>Please close this window/tab.</p></body></html>";

      return Task.FromResult(-1);
    }
  }


  /// <summary>
  /// Handles a restart request and terminates the server while starting a javascript listener for the heartbeat 
  /// message.  When the server has restarted and is able to send the heartbeat message, the javascipt redirects
  /// back the the page that was active when the /restart was requested.
  /// </summary>
  [HttpUri("/restart")]
  public class Restart : HttpOperation
  {
    public override Task<int> Process()
    {
      var href = string.IsNullOrWhiteSpace(Request.Headers["Referer"]) ? "/" : Request.Headers["Referer"];

      Content = @$"
      <!doctype html><html><body><h1>Restarting</h1><p>Server restart was requested.</p><p>Returning to <b>{href}</b> when the server is running again.</p>
      
      <script>
        let restarting = false;
        const eventSource = new EventSource('/heartbeat');
        eventSource.onmessage = (event) =>
        {{
          if( restarting )  window.location.replace(""{href}"");
        }}
        eventSource.onerror = () => 
        {{
          if (eventSource.readyState === EventSource.CONNECTING)
          {{
            restarting = true;
          }}
        }};
      </script></body></html>";

      return Task.FromResult(1);
    }
  }


  /// <summary>
  /// Handles requests for the heartbeat server sent event.
  /// </summary>
  [HttpUri("/heartbeat")]
  public class Heartbeat : HttpOperation, IHttpStream
  {
    public override async Task<int> Process()
    {
      byte[] buffer = Encoding.UTF8.GetBytes($"data: heartbeat\n\n");

      var loopForever = true;
      var value = GetQueryStringValue("limit");
      var limit = 0L;
      var counter = 0L;

      if( value != null && value.Length == 1 && long.TryParse(value[0], out limit) )
      {
        loopForever = false;
      }

      while( loopForever || counter++ < limit )
      {
        SelfHostWebLog.WriteLine("Sending heartbeat.");

        Response.OutputStream.Write(buffer, 0, buffer.Length);
        Response.OutputStream.Flush();

        await Task.Delay(1000);
      }

      return await base.Process();
    }
  }
}
