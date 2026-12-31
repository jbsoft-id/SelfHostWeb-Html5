
using System.Text.Json;

using jbSoft.Reusable;


[HttpUri("/brokenstreamer")]
public class BrokenStreamer : HttpOperation, IHttpStream
{
  public override Task<int> Process()
  {
    throw new Exception("Stream exception.");
  }
}