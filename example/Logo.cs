
using jbSoft.Reusable;


[HttpUri("/logo.png")]
public class Logo : HttpOperation
{
  public override Task<int> Process()
  {
    LoadContentFromResource("logo.png");

    return base.Process();
  }
} 