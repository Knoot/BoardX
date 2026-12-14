using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

var output=Path.GetFullPath(args[0]);
using var first=JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"api-study.json")));
using var second=JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"positive-sample.json")));
int count=0,normalizable=0,normalizedExact=0,normalizedDisplay=0,baseExact=0,baseDisplay=0;
var exceptions=new List<object>();
string Display(double accuracy)=>(accuracy*100).ToString("F2",CultureInfo.InvariantCulture)+"%";
foreach(var root in new[]{first.RootElement,second.RootElement})
foreach(var row in root.GetProperty("samples").EnumerateArray()) {
    count++;
    var maximum=row.GetProperty("leaderboardMaxScore").GetDouble();
    var multiplier=row.GetProperty("legacyMultiplier").GetDouble();
    var score=row.GetProperty("legacyModifiedScore").GetDouble();
    var baseScore=row.GetProperty("legacyBaseScore").GetDouble();
    var raw=row.GetProperty("v2Accuracy").GetDouble();
    var baseRatio=baseScore/maximum;
    if(baseRatio==raw)baseExact++;
    if(Display(baseRatio)==Display(raw))baseDisplay++;
    if(multiplier>0 && maximum>0) {
        normalizable++;
        var candidate=score/(maximum*multiplier);
        if(candidate==raw)normalizedExact++;
        if(Display(candidate)==Display(raw))normalizedDisplay++;
    } else exceptions.Add(new {sample=count,reason="nonpositive-multiplier",v2Accuracy=raw});
}
var result=new {level="offline .NET 10 using the BoardX F2 expression; not a Unity runtime test",samples=count,normalizable,normalizedExact,normalizedDisplay,baseExact,baseDisplay,exceptions,formulaContract="Insufficient Evidence outside sampled inputs"};
var json=JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true});
File.WriteAllText(Path.Combine(output,"format-results.json"),json+Environment.NewLine);
Console.WriteLine(json);
