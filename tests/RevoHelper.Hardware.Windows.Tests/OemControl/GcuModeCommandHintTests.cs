using RevoHelper.Hardware.Windows.OemControl;

namespace RevoHelper.Hardware.Windows.Tests.OemControl;

public sealed class GcuModeCommandHintTests
{
    [Theory]
    [InlineData("""{"Action":"OPERATING_OFFICE_MODE","ProfileIndex":0}""", "OPERATING_OFFICE_MODE", 0, 0)]
    [InlineData("""{"Action":"OPERATING_GAMING_MODE","ProfileIndex":0}""", "OPERATING_GAMING_MODE", 1, 0)]
    [InlineData("""{"Action":"OPERATING_TURBO_MODE","ProfileIndex":0}""", "OPERATING_TURBO_MODE", 2, 0)]
    [InlineData("""{"Action":"OPERATING_TURBO_MODE"}""", "OPERATING_TURBO_MODE", 2, null)]
    [InlineData("""{"Action":"OPERATING_CUSTOM_MODE","ProfileIndex":1}""", "OPERATING_CUSTOM_MODE", 3, 1)]
    [InlineData("""{"Action":"OPERATING_CUSTOM_MODE","ProfileIndex":"2"}""", "OPERATING_CUSTOM_MODE", 3, 2)]
    [InlineData("""{"Action":"OPERATING_CUSTOM_MODE"}""", "OPERATING_CUSTOM_MODE", 3, null)]
    [InlineData("""{"Action":"SET_CPU_CORE_OFFSET_SILENT","SILENT":1}""", "SET_CPU_CORE_OFFSET_SILENT", 2, null)]
    [InlineData("""{"Action":"SET_CPU_CORE_OFFSET_EXTREME","EXTREME":1}""", "SET_CPU_CORE_OFFSET_EXTREME", 2, null)]
    public void TheOfficialModeActions_AreHints(string payload, string action, int mode, int? profileIndex)
    {
        Assert.Equal(new GcuModeCommandHint(action, mode, profileIndex), GcuModeCommandHint.Parse(payload));
    }

    [Theory]
    [InlineData("""{"Action":"GETSTATUS"}""")]
    [InlineData("""{"Action":"GET_FAN_SPEED_CURVE_SETTING"}""")]
    [InlineData("""{"Action":"SET_OPERATING_MODE_DETAIL","PL1":"45"}""")]
    [InlineData("""{"Action":"operating_office_mode"}""")]
    [InlineData("""{"action":"OPERATING_OFFICE_MODE"}""")]
    [InlineData("""{"Action":0}""")]
    [InlineData("""{"ProfileIndex":0}""")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("")]
    public void AnythingElse_IsNoHint(string payload)
    {
        Assert.Null(GcuModeCommandHint.Parse(payload));
    }

    // The same evidence the mode switch confirms its own commands with: anything less keeps the reads going.
    [Theory]
    [InlineData("""{"Action":"OPERATING_OFFICE_MODE","ProfileIndex":0}""", """{"OperatingMode":0}""", true)]
    [InlineData("""{"Action":"OPERATING_OFFICE_MODE","ProfileIndex":0}""", """{"OperatingMode":0,"OfficeProfileIndex":0}""", true)]
    [InlineData("""{"Action":"OPERATING_OFFICE_MODE","ProfileIndex":0}""", """{"OperatingMode":0,"OfficeProfileIndex":1}""", false)]
    [InlineData("""{"Action":"OPERATING_OFFICE_MODE","ProfileIndex":0}""", """{"OperatingMode":1}""", false)]
    [InlineData("""{"Action":"OPERATING_GAMING_MODE","ProfileIndex":0}""", """{"GamingProfileIndex":0}""", false)]
    [InlineData("""{"Action":"OPERATING_TURBO_MODE","ProfileIndex":0}""", """{"OperatingMode":2,"Silent":0,"Extreme":1}""", true)]
    [InlineData("""{"Action":"OPERATING_CUSTOM_MODE","ProfileIndex":1}""", """{"OperatingMode":3,"CustomProfileIndex":1}""", true)]
    [InlineData("""{"Action":"OPERATING_CUSTOM_MODE","ProfileIndex":1}""", """{"OperatingMode":3,"CustomProfileIndex":0}""", false)]
    [InlineData("""{"Action":"OPERATING_CUSTOM_MODE","ProfileIndex":1}""", """{"OperatingMode":3}""", false)]
    [InlineData("""{"Action":"OPERATING_CUSTOM_MODE","ProfileIndex":5}""", """{"OperatingMode":3,"CustomProfileIndex":5}""", false)]
    // Without a slot in the command, the status must name one the home page can show.
    [InlineData("""{"Action":"OPERATING_CUSTOM_MODE"}""", """{"OperatingMode":3,"CustomProfileIndex":2}""", true)]
    [InlineData("""{"Action":"OPERATING_CUSTOM_MODE"}""", """{"OperatingMode":3}""", false)]
    [InlineData("""{"Action":"OPERATING_CUSTOM_MODE"}""", """{"OperatingMode":3,"CustomProfileIndex":7}""", false)]
    // A strategy counts only in Turbo, with its own flag and not the other one.
    [InlineData("""{"Action":"SET_CPU_CORE_OFFSET_SILENT","SILENT":1}""", """{"OperatingMode":2,"Silent":1,"Extreme":0}""", true)]
    [InlineData("""{"Action":"SET_CPU_CORE_OFFSET_SILENT","SILENT":1}""", """{"OperatingMode":2,"Silent":0,"Extreme":1}""", false)]
    [InlineData("""{"Action":"SET_CPU_CORE_OFFSET_SILENT","SILENT":1}""", """{"OperatingMode":2,"Silent":1,"Extreme":1}""", false)]
    [InlineData("""{"Action":"SET_CPU_CORE_OFFSET_SILENT","SILENT":1}""", """{"OperatingMode":1,"Silent":1,"Extreme":0}""", false)]
    [InlineData("""{"Action":"SET_CPU_CORE_OFFSET_SILENT","SILENT":1}""", """{"Silent":1,"Extreme":0}""", false)]
    [InlineData("""{"Action":"SET_CPU_CORE_OFFSET_EXTREME","EXTREME":1}""", """{"OperatingMode":2,"Silent":0,"Extreme":1}""", true)]
    [InlineData("""{"Action":"SET_CPU_CORE_OFFSET_EXTREME","EXTREME":1}""", """{"OperatingMode":1,"Silent":0,"Extreme":1}""", false)]
    [InlineData("""{"Action":"SET_CPU_CORE_OFFSET_EXTREME","EXTREME":1}""", """{"OperatingMode":2,"Silent":1,"Extreme":1}""", false)]
    [InlineData("""{"Action":"SET_CPU_CORE_OFFSET_EXTREME","EXTREME":1}""", """{"OperatingMode":2,"Extreme":1}""", false)]
    [InlineData("""{"Action":"SET_CPU_CORE_OFFSET_EXTREME","EXTREME":1}""", """{"Extreme":1}""", false)]
    public void OnlyAStatusShowingTheTargetItself_ConfirmsIt(string command, string status, bool confirmed)
    {
        var hint = Assert.IsType<GcuModeCommandHint>(GcuModeCommandHint.Parse(command));
        var parsed = Assert.IsType<GcuCpuPolicyStatus>(GcuCpuPolicyStatusParser.Parse(status));
        Assert.Equal(confirmed, hint.IsConfirmedBy(parsed));
    }
}
