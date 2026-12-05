// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Battle;
using Xeno.Combat;
namespace Xeno.Tests.Domain;
/// <summary>Original allocator/free and Spawn flag matrix; native receipts in item8b/*count-native.json.</summary>
internal static class KernelTaskCountContracts
{
 private sealed class Host():BattleEffectHostBase(()=>0){public override int ActionResult(BattleEffectTask t)=>throw new Exception();}
 public static void Run()
 {
  foreach(bool open in new[]{false,true})foreach(bool parentMarked in new[]{false,true}){
   var vm=new BattleEffectVm(new Host()){CountTasks=open,CountedTasks=7};var child=new BattleEffectTask();vm.Add(child);
   if(child.Counted!=open||vm.CountedTasks!=(open?8:7))throw new Exception("8001cc18 global allocation matrix");
   // Parent's allocation mark is intentionally not an allocator input (native matrix includes both).
   _=parentMarked;
  }
  foreach(int count in new[]{0,5}){
   var vm=new BattleEffectVm(new Host());vm.OpenTaskCount();var old=new BattleEffectTask();vm.Add(old);vm.CloseTaskCount();vm.OpenTaskCount();vm.CountedTasks=count;vm.Release(old);
   if(unchecked((uint)vm.CountedTasks)!=unchecked((uint)(count-1)))throw new Exception("8001ce04 old marked free");
   if(count==0){vm.Add(new BattleEffectTask());if(vm.CountedTasks!=0)throw new Exception("Kernel uint wrap back to zero");}
  }
  byte[] bank=[0,1,4,0,0,0,0x8e];
  foreach(bool open in new[]{false,true})foreach(bool status in new[]{false,true}){
   var vm=new BattleEffectVm(new Host()){CountTasks=open};var parent=new BattleEffectTask();parent.Initialize();if(status)parent.Set32(0xb0,0x100);
   var child=vm.Spawn(parent,bank,0);
   if(vm.CountTasks!=open||child.Counted!=(open&&!status)||((child.U32(0xb0)&0x100)!=0)!=status)throw new Exception("80023b84 native count suppression/restore matrix");
   bool failed=false;try{vm.Spawn(parent,[],0);}catch(IndexOutOfRangeException){failed=true;}
   if(!failed||vm.CountTasks!=open)throw new Exception("Spawn exception did not restore incoming count flag");
   byte[] camera=[0,0x42,4,0,0,0,0x8e];failed=false;try{vm.Spawn(parent,camera,0);}catch(BattleEffectException){failed=true;}
   if(!failed||vm.CountTasks!=open)throw new Exception("TypeStart exception did not restore incoming count flag");
  }
  var countVm=new BattleEffectVm(new Host());var displays=new BattleDamageDisplays{Random=()=>0,CountWindow=()=>countVm.CountWindow,CountChange=d=>countVm.CountedTasks=unchecked(countVm.CountedTasks+d)};countVm.Objects=displays;
  countVm.OpenTaskCount();displays.Begin(0,0,10,new(),driver:false);displays.Begin(0,0,11,new(),driver:false);
  if(countVm.CountedTasks!=1)throw new Exception("Replacement did not free before allocate");
  long serial=displays[0].Serial;countVm.CloseTaskCount();countVm.OpenTaskCount();displays.Cancel(0,serial);
  if(countVm.CountedTasks!=-1)throw new Exception("Popup old-window cancel did not decrement current counter");
  displays.Begin(0,0,12,new(),driver:false);if(countVm.CountedTasks!=0)throw new Exception("Popup allocation did not wrap counter to zero");displays.Cancel(0,displays[0].Serial);
  countVm.OpenTaskCount();displays.Begin(0,0,10,new());if(countVm.CountedTasks!=2||countVm.PendingTasks!=1)throw new Exception("Total must count, and only total is allowed");
  displays.AdvanceTick();if(countVm.CountedTasks!=3)throw new Exception("Total copy not counted");
  displays.EndTotal();for(int i=0;i<90;i++)displays.AdvanceTick();if(countVm.CountedTasks!=0)throw new Exception("Popup/copy expiry not freed exactly once");
  countVm.OpenTaskCount();displays.Begin(0,0,1,new());countVm.CloseTaskCount();countVm.OpenTaskCount();displays.EndTotal();
  if(countVm.CountedTasks!=-1)throw new Exception("Old total free did not decrement new counter");displays.Cancel(0,displays[0].Serial);
  Console.WriteLine("XENO_KERNEL_COUNT_PASS allocator4 spawn4 oldfree2 wrap=1 popup_replace_cancel_expire=1 copy_expire=1 total_cross_reset=1 exception_restore=1");
 }
 /// <summary>Original disc assets and an explicitly declared local unit party; no card, save DTO or campaign snapshot.</summary>
 public static void RunDriver(string discImage)
 {
  DriverCase(discImage,cancel:false);
  DriverCase(discImage,cancel:true);
  Console.WriteLine("XENO_BATTLE_DRIVER_LIFECYCLE_PASS new_driver_preframes=2 camera_before_open=1 fragment_window_continuous=1 return_close=1 entry_header_once_before_count=1 full_ap_cancel=1 reentry_new_driver=1");
 }
 private static void DriverCase(string discImage,bool cancel)
 {
  using var disc=Xeno.Disc.XenoDisc.OpenImage(discImage);
  var world=Xeno.XenoNewGame.Create(disc);
  // Deliberately declared unit values, not earned resources. Large HP and no EP keep this case on the ordinary Attack page.
  foreach(int id in new[]{0,2,5})
  {
   var member=world.Roster.Get(id);member.Available=true;member.Mounted=false;
   member.ApPerTurn=6;member.Hp=member.MaxHp=20000;member.Ep=0;member.MaxEp=0;
  }
  world.Roster.SetActive([0,2,5]);world.Roster.Get(2).Abilities0=0x8000;
  var row=Xeno.Disc.BattleArenaSource.Formation(Xeno.Disc.FieldArchive.Load(disc,241).Encounters,2);
  var source=Xeno.Disc.BattleSource.Load(disc,row);var arena=Xeno.Disc.BattleArenaSource.Load(disc,row);
  var encounter=BattleEncounter.FromDisc(world,disc,241,2);var state=encounter.State;
  var playback=new Xeno.Battle.BattlePlayback(encounter,disc,source.Formation.EnemySet,source.ArenaConfiguration,world.NextRandom,Xeno.BattleEntryMode.Encounter,arena.ModelParts);
  playback.Vm.PictureSlots=world.PictureSlots;playback.Camera.RestoreMode=1;
  var player=new Xeno.Tests.RouteBattlePlayer(_=>{});var clock=new Xeno.Battle.BattleFrameClock();
  int first=-1,opened=-1,window=-1,attackQueues=0,cancelFrame=-1,reentryFirst=-1;
  long approach=-1,lastAttack=-1,returned=-1;bool cancelled=false,reenterPressed=false;
  BattleEffectTask? pendingWitness=null;int endEntry=-1,headerCleared=-1;bool witnessReleased=false;
  for(int frame=0;frame<12000;frame++)
  {
   var queue=state.Queue;var sequence=queue.Playback;
   bool own=queue.Actor?.Slot==1;
   bool doCancel=cancel&&!cancelled&&window>0&&own&&queue.Program==BattleProgram.PlayerApproach&&sequence.Completed>=approach&&encounter.PlayerCanAct&&state.RemainingAp==6&&state.Controls.AttackPage;
   long beforePreview=state.Controls.PreviewReset;
   // The full-AP cancel and re-entry are ordinary edge-triggered controller buttons.
   int buttons;
   if(doCancel)buttons=0x40;
   else if(cancelled&&!reenterPressed&&frame==cancelFrame+1)buttons=0;
   else if(cancelled&&!reenterPressed){buttons=0x20;reenterPressed=true;}
   else {string? button=player.Step(encounter);buttons=button==null?0:Xeno.Tests.RouteBattlePlayer.Mask(button);}
   encounter.SetButtons(buttons);var advanced=encounter.AdvanceTick();if(!advanced.Succeeded)throw new Exception(advanced.Error);
   own=queue.Actor?.Slot==1;
   if(first<0&&own&&queue.Program==BattleProgram.PlayerApproach&&sequence.AwaitingPlayback){first=frame;approach=sequence.Requested;}
   if(cancelled&&reentryFirst<0&&own&&queue.Program==BattleProgram.PlayerApproach&&sequence.AwaitingPlayback&&sequence.Requested!=approach)reentryFirst=frame;
   if(window>0&&own&&queue.Program==BattleProgram.PlayerAttack&&sequence.AwaitingPlayback&&sequence.Current.Kind==BattleActionKind.Return)
   {
    if(returned<0)
    {
     // A declared live kernel task holds the real count barrier. No count value or owner mark is edited.
     pendingWitness=new BattleEffectTask {Name="declared full-end pending witness"};pendingWitness.Initialize();playback.Vm.Add(pendingWitness);
     playback.Vm.SignalRaised=true;playback.Vm.VoiceLoaded=true;playback.Vm.VoicedMask=1;endEntry=frame;
    }
    returned=sequence.Requested;
   }
   playback.Frame(clock,playback.UpdateCamera);playback.UpdateCamera();clock.End(Xeno.Battle.BattleFrameCost.Elapsed(state));
   if(first>=0&&window<0)
   {
    if(playback.Camera.RestoreMode!=0)throw new Exception("Driver camera restore was not zero during pre-open frames");
    if(playback.Vm.CountTasks)
    {
     opened=frame;window=playback.Vm.CountWindow;
     if(opened-first!=2)throw new Exception("New driver did not run exactly two ordinary pre-open frames");
    }
   }
   if(pendingWitness!=null&&!witnessReleased)
   {
    if(headerCleared<0&&!playback.Vm.SignalRaised&&!playback.Vm.VoiceLoaded)
    {
     if(!sequence.AwaitingPlayback||!playback.Vm.CountTasks||playback.Vm.CountWindow!=window||playback.Vm.PendingTasks<=0)throw new Exception("Full-end header did not clear before its pending-count wait");
     headerCleared=frame;
     // An effect may set the signal while the driver waits. Entry-only clearing must not repeat.
     playback.Vm.SignalRaised=true;playback.Vm.VoiceLoaded=true;playback.Vm.VoicedMask=1;
    }
    else if(headerCleared>=0&&(!playback.Vm.SignalRaised||!playback.Vm.VoiceLoaded))throw new Exception("Full-end header was cleared more than once");
    if(headerCleared>=0&&frame>=headerCleared+2){playback.Vm.Release(pendingWitness);witnessReleased=true;}
    if(headerCleared<0&&frame-endEntry>600)throw new Exception("Full-end header remained uncleared behind the pending-count barrier");
   }
   if(doCancel)
   {
    if(state.Controls.PreviewReset!=beforePreview+1||playback.Vm.CountTasks||playback.Vm.CountedTasks!=0||playback.Camera.RestoreMode!=0)throw new Exception("Full-AP ordinary cancel did not close only the preview driver");
    var sprite=playback.Sprites[1]??throw new Exception("Cancel sprite missing");var home=playback.Home(1);
    if(sprite.S32(0)!=(home.Item1<<16)||sprite.S32(8)!=(home.Item2<<16)||sprite.S32(4)!=(sprite.S16(0x84)<<16)||sprite.Animation!=sprite.S8(0xb0)||sprite.Cycle!=null)throw new Exception("Cancel did not restore home/ground/stance/clear cycle");
    cancelled=true;cancelFrame=frame;
   }
   if(cancelled)
   {
    if(frame==cancelFrame+1&&(playback.Vm.CountTasks||playback.Vm.CountedTasks!=0))throw new Exception("PreviewReset was processed more than once");
    if(reentryFirst>=0&&playback.Vm.CountTasks)
    {
     if(frame-reentryFirst!=2||playback.Vm.CountWindow-window!=2||playback.Camera.RestoreMode!=0)throw new Exception("Re-entry did not create a distinct driver after two ordinary frames");
     Console.WriteLine($"XENO_DRIVER_CANCEL_PASS approach={approach} old_window={window} reentry_window={playback.Vm.CountWindow} preframes={frame-reentryFirst}");return;
    }
    continue;
   }
   if(window>0&&own&&queue.Program is BattleProgram.PlayerApproach or BattleProgram.PlayerAttack)
   {
    if(sequence.AwaitingPlayback&&returned<0&&(!playback.Vm.CountTasks||playback.Vm.CountWindow!=window))throw new Exception("Partial player queue closed or reopened the native driver window");
    if(queue.Program==BattleProgram.PlayerAttack&&sequence.AwaitingPlayback&&lastAttack!=queue.Requested){attackQueues++;lastAttack=queue.Requested;}
   }
   if(returned>=0&&sequence.Completed>=returned)
   {
    if(cancel)throw new Exception("Cancel fixture spent AP before reaching full-AP cancel");
    if(playback.Vm.CountTasks||playback.Vm.CountedTasks!=0||attackQueues<2||state.DeathblowsTriggered==0||headerCleared<0||!witnessReleased||!playback.Vm.SignalRaised||!playback.Vm.VoiceLoaded)throw new Exception("Native Return did not close a complete basic/deathblow driver");
    Console.WriteLine($"XENO_DRIVER_RETURN_PASS approach={approach} window={window} partial_queues={attackQueues} return={returned} count=0");return;
   }
  }
  throw new Exception("Driver lifecycle fixture exceeded its frame budget");
 }

}
