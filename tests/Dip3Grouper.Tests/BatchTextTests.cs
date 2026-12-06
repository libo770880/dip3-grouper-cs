using Xunit;

namespace Dip3Grouper.Tests;

public class BatchTextTests
{
    [Fact]
    public void EmptyCells_DoNotShiftDiagnosisOrProcedure()
    {
        var rows = GrouperService.ParseBatchText(
            "病案号\t主要诊断编码\t其他诊断编码\t主要手术操作编码\r\n" +
            "\tA09.901\t\t44.1300x001\r\n" +
            "MZ002\tP07.100\t\t\r\n");

        Assert.Equal(2, rows.Count);
        Assert.Equal("", rows[0]["病案号"].GetString());
        Assert.Equal("A09.901", rows[0]["主要诊断编码"].GetString());
        Assert.Equal("", rows[0]["其他诊断编码"].GetString());
        Assert.Equal("44.1300x001", rows[0]["主要手术操作编码"].GetString());
        Assert.Equal("", rows[1]["主要手术操作编码"].GetString());
    }

    [Fact]
    public void UnnamedColumn_KeepsItsPosition()
    {
        var row = Assert.Single(GrouperService.ParseBatchText("\t主要诊断编码\r\nunused\tA09.901"));
        Assert.Equal("A09.901", row["主要诊断编码"].GetString());
        Assert.False(row.ContainsKey(""));
    }

    [Fact]
    public void HeaderWithoutCase_ReportsAnError()
    {
        Assert.Throws<InvalidOperationException>(() => GrouperService.ParseBatchText("病案号\t主要诊断编码"));
    }

    [Fact]
    public void JsonError_IdentifiesTheRecord()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            GrouperService.ParseBatchText("{\"mainDiag\":\"A09.901\"}\n[]"));
        Assert.Contains("第 2 条", error.Message);
    }
}
