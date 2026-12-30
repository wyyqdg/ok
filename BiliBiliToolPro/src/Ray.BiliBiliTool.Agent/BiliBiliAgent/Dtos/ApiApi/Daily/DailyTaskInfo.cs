namespace Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Daily;

public class DailyTaskInfo
{
    [System.Text.Json.Serialization.JsonRequired]
    public bool Login { get; set; }

    [System.Text.Json.Serialization.JsonRequired]
    public bool Watch { get; set; }

    public long Coins { get; set; }

    [System.Text.Json.Serialization.JsonRequired]
    public bool Share { get; set; }

    public bool Email { get; set; }

    public bool Tel { get; set; }

    public bool Safe_question { get; set; }

    public bool Identify_card { get; set; }
}
