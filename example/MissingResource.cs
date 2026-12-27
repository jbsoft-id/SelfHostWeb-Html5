
using System.Net;

using jbSoft.Reusable;


[HttpUri("/missingresource")]
public class MissingResource : AppTemplateBase
{
  public async override Task<int> Process()
  {
    LoadContentFromResource("missingresource.ico");

    return await base.Process();
  }
}