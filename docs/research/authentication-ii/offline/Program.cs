using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using BoardX.FriendsResearch;

int assertions=0;
void Check(bool condition,string name) { assertions++; if (!condition) throw new Exception(name); }
Check(Comparison.LegacyPages(1).SequenceEqual(new[]{1}),"first page");
Check(Comparison.LegacyPages(2).SequenceEqual(new[]{1,2}),"12 to 10 boundary");
Check(Comparison.LegacyPages(6).SequenceEqual(new[]{5}),"aligned page");
Check(Comparison.LegacyPages(10).SequenceEqual(new[]{8,9}),"block boundary");
Check(Comparison.LegacyPages(11).SequenceEqual(new[]{9,10}),"next block overlap");
for (int p=1;p<=10000;p++)
{
    var pages=Comparison.LegacyPages(p);var indices=pages.SelectMany(n=>Enumerable.Range((n-1)*12,12)).ToHashSet();
    Check(Enumerable.Range((p-1)*10,10).All(indices.Contains),"deep page coverage");
    Check(pages.Length is 1 or 2,"bounded page reads");
}
Row R(string player,string score,int rank,long value)=>new() {Player=player,Score=score,Rank=rank,Value=value};
var legacy=new[]{R("test-a","test-score-a",41,100),R("test-b","test-score-b",57,90)};
var comparison=JsonSerializer.SerializeToElement(Comparison.Compare(new[]{legacy[1]},legacy,1));
Check(comparison.GetProperty("samePlayers").GetBoolean(),"slice players");
Check(comparison.GetProperty("sameRanks").GetBoolean(),"global ranks preserved");
var mismatch=JsonSerializer.SerializeToElement(Comparison.Compare(new[]{R("test-other","test-other-score",1,20)},legacy,0));
Check(mismatch.GetProperty("mismatchCount").GetInt32()==1,"mismatch detected");
var empty=new Dictionary<int,Capture> { [1]=new Capture { Page=1, More=false, You=null } };
Check(Comparison.Complete(empty,out var total) && total==0,"empty terminal");
var gap=new Dictionary<int,Capture> { [2]=new Capture { Page=2,More=false,Rows=new(){legacy[0]} } };
Check(!Comparison.Complete(gap,out _),"missing first page not complete");
var full=new Dictionary<int,Capture> { [1]=new Capture { Page=1,More=true,Rows=Enumerable.Repeat(legacy[0],10).ToList() },[2]=new Capture { Page=2,More=false,Rows=new(){legacy[1]} } };
Check(Comparison.Complete(full,out total) && total==11,"complete two pages");
full.Remove(2); Check(!Comparison.Complete(full,out _),"partial set never complete");
full[1].Rows.RemoveAt(0); Check(!Comparison.Complete(full,out _),"short nonterminal not complete");

// Synthetic callback delivery only. The tokens below are labels, not Steam data.
var callbacks=new List<Action<int,string>>();string gameCache="game-label";string? ownResult=null;
callbacks.Add((handle,label)=>gameCache=label); // Same missing-handle-check pattern as the inspected game handler.
callbacks.Add((handle,label)=>{if(handle==2) ownResult=label;});
foreach(var callback in callbacks) callback(2,"boardx-label");
Check(ownResult=="boardx-label" && gameCache=="boardx-label","filtering own callback does not protect game cache");
var existingHandles=new HashSet<int> {1,2}; existingHandles.Remove(2);
Check(existingHandles.SetEquals(new[]{1}),"mock cancel scoped to owned handle");
Console.WriteLine(JsonSerializer.Serialize(new {outcome="Passed",assertions,meaning="synthetic algorithm/mock only; not Steam or game validation"}));
