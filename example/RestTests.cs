
using jbSoft.Reusable;


[HttpUri("/resttests")]
public class RestTests : AppTemplateBase
{
  public async override Task<int> Process()
  {
    View = FetchTemplateFromResource("RestTests.html");

    return await base.Process();
  }
}