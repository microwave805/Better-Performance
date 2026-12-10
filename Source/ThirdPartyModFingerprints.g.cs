using System;
using System.Collections.Generic;

namespace BaroTurbo;

internal static class ThirdPartyModFingerprints
{
    internal static readonly Dictionary<string, ulong[]> CSharpHashes = new(StringComparer.Ordinal)
    {
        ["AC6Targeting::UpdateTargeting"] = new[] { 0xE9982B73D65940F0UL },
        ["DHD::SpriteStatesPostfix.HullDeformationPatches.UpdateSpriteStatesPostfix"] = new[] { 0xFC548235D6FAFB30UL },
        ["DHD::StructureDrawPostfix"] = new[] { 0x8508531562A88E09UL },
        ["DHD::StructureDrawPrefix"] = new[] { 0xACF05143B1D9E941UL },
        ["HomeAndHarbor::ConvertedItem.GetHash"] = new[] { 0x33E62170D56D2A77UL },
        ["HomeAndHarbor::ConvertedItem.Layout"] = new[] { 0x59A82EAC03E72E1AUL },
        ["HomeAndHarbor::CreatureResourceGeneratorComponent.Update"] = new[] { 0x2A0F53839AD3718DUL, 0x68E7535D5FDE1C3FUL },
        ["HomeAndHarbor::OutpostManagementUI.GetResourceGenerationForResource"] = new[] { 0x6F4207EB024F8639UL },
        ["HomeAndHarbor::OutpostManagementUI.SelectTab"] = new[] { 0xC847797C52061CB7UL },
        ["HomeAndHarbor::OutpostManagementUI.SetOpen"] = new[] { 0x71B2D4C9BD3608D0UL },
        ["HomeAndHarbor::OutpostManagementUI.UpdateResourceIndicatorVisibilities"] = new[] { 0x04864D9A2FC05439UL },
        ["HomeAndHarbor::OutpostOverviewUI.Refresh"] = new[] { 0x37B0DA9270B67CDBUL },
        ["HomeAndHarbor::OutpostResourcesUI.UpdateUI"] = new[] { 0x42EC2D5C12B36B92UL },
        ["HomeAndHarbor::ResearchManager.AddResearchPoints"] = new[] { 0x9EE47E4C01EB6E20UL },
        ["HomeAndHarbor::ResearchManager.ClientUpdateResearch"] = new[] { 0x2E573DDBACD8EF00UL },
        ["HomeAndHarbor::ResearchManager.TryGetResearchManagerForCampaign"] = new[] { 0x092481E5FB6DBDE6UL },
        ["MovableWrecks::Plugin.ThinkHook"] = new[] { 0x3F206816365C8FE6UL, 0x893E45C5820435CBUL },
        ["Neurotrauma::Hooks.OnThinkUpdate"] = new[] { 0xD8E656DDADA5BBCDUL, 0xDF66B4175D9EC9E3UL },
        ["Neurotrauma::NTHumanUpdate.ThinkUpdate"] = new[] { 0x88F83F315918F58CUL, 0xAE4B139EBDC13077UL },
        ["NoHalo::RenderLightMapPrefix"] = new[] { 0x808DFDFC83991592UL, 0xDC9869BFD9835954UL },
        ["NotDeadYet::FilterDisabledNames"] = new[] { 0x2743F67EA3857A90UL },
        ["NotDeadYet::FilterHealthBar"] = new[] { 0x17AC4769773BE001UL },
        ["NotDeadYet::WorldHudTranspiler"] = new[] { 0x7B337992A59C0F45UL },
        ["PatchSafety::Neurotrauma.ProstheticSlotPatch.DrawSlot_Postfix"] = new[] { 0x4EB8685A3E5DE6BBUL, 0xC15645E2ED32426BUL },
        ["PatchSafety::Neurotrauma.SurgeryTableController_Update_Postfix"] = new[] { 0x257DCEE0DA7BAA55UL, 0xD029EC06F2B03AD3UL },
        ["PatchSafety::Neurotrauma.SurgeryTableController_Update_Prefix"] = new[] { 0x598275C77AEA82DAUL, 0x8D6C7695E9AC9648UL },
        ["PatchSafety::RadioSelf.LightFinalizer"] = new[] { 0xDDA22B689E8A04ACUL },
        ["PatchSafety::RadioSelf.LightPrefix"] = new[] { 0x25826F282DBBC00BUL },
        ["PatchSafety::SoundproofWalls.Plugin.SPW_Draw_Postfix"] = new[] { 0x483BCA461F5AD128UL },
        ["PatchSafety::SoundproofWalls.Plugin.SPW_Draw_Prefix"] = new[] { 0x555AE4C7115A30B9UL },
        ["PatchSafety::SoundproofWalls.Plugin.SPW_ItemComponent_PlaySound"] = new[] { 0x1A1AB50E01E93D04UL, 0x699A5965FF313BCBUL },
        ["PatchSafety::SoundproofWalls.Plugin.SPW_ItemComponent_StopSounds"] = new[] { 0x32B3D08073F110CFUL },
        ["PatchSafety::SoundproofWalls.Plugin.SPW_ItemComponent_UpdateSounds"] = new[] { 0xBBA8377730E382B9UL },
        ["PatchSafety::SoundproofWalls.Plugin.SPW_SoundPlayer_PlaySound"] = new[] { 0xEDF3067BF9E36EA5UL },
        ["PatchSafety::SoundproofWalls.Plugin.SPW_StatusEffect_PlaySound"] = new[] { 0x990A66F40311797EUL },
        ["SoundproofWalls::spw_serverupdate"] = new[] { 0x73CD69B502084C26UL },
    };

    internal static readonly Dictionary<string, ulong[]> LuaHashes = new(StringComparer.Ordinal)
    {
        ["Lua::EnhancedImmersion.ControlLocalPlayer"] = new[] { 0x852268A6FC4A4BEEUL },
        ["Lua::EnhancedReactors.Update"] = new[] { 0x4D03DE40E3CD6B3DUL },
        ["Lua::GunnerOverlay.Patch"] = new[] { 0x72BD365E07F7B1E0UL },
        ["Lua::LimbHotkeys.Patch"] = new[] { 0xFD500305352B3B56UL },
        ["Lua::LimbHotkeys.Think"] = new[] { 0xFD500305352B3B56UL },
        ["Lua::MidiMod.ControlLocalPlayer"] = new[] { 0xD849DC59AA4EBB8CUL },
        ["Lua::MidiMod.GUI.Think"] = new[] { 0xDC1A1E42B022BC43UL },
        ["Lua::MidiMod.GuiPatch"] = new[] { 0xDC1A1E42B022BC43UL },
        ["Lua::MidiMod.JitterPump"] = new[] { 0xF5373812CDE4904DUL },
        ["Lua::MidiMod.LiveConfig"] = new[] { 0xA4EA9FA317B387A7UL },
        ["Lua::MidiMod.ParsePump"] = new[] { 0x89D5B063827F409BUL },
        ["Lua::MidiMod.Player.Think"] = new[] { 0xD849DC59AA4EBB8CUL },
        ["Lua::MidiMod.RangeSync"] = new[] { 0xE5E060C8D837A737UL },
        ["Lua::MidiMod.Server.BuffApply"] = new[] { 0xD849DC59AA4EBB8CUL },
        ["Lua::MidiMod.SoundTick"] = new[] { 0x2A9BE439D327C101UL },
        ["Lua::MidiMod.SpwCompatLoad"] = new[] { 0x8FDF964BF50BA9FDUL },
        ["Lua::NTCSLobotomy.ClientUpdate"] = new[] { 0xCE81183ADD8B8863UL },
        ["Lua::RealSonar.SoundVolume"] = new[] { 0x592EFA5790207BFDUL },
        ["Lua::RealSonar.Think"] = new[] { 0x75EA384973BC3903UL },
        ["Lua::UC.CamGuard"] = new[] { 0x4EB245E2F5B13C0FUL },
        ["Lua::UC.ClientThink"] = new[] { 0x4EB245E2F5B13C0FUL },
        ["Lua::UC.FrozenPatch"] = new[] { 0xD5A7F0772785A7EFUL },
        ["Lua::UC.ServerThink"] = new[] { 0xA0E73AD61BDE37E6UL },
        ["Lua::UC.SoundUpdate"] = new[] { 0x4EB245E2F5B13C0FUL },
        ["Lua::UnconsciousHealthbars.DrawFront"] = new[] { 0x6604206C5C17E3A9UL },
        ["Lua::UnconsciousHealthbars.Think"] = new[] { 0x6604206C5C17E3A9UL },
        ["Lua::Unzoom.ControlLocalPlayer"] = new[] { 0x1A85E8F0345DF288UL },
        ["Lua::ZoomKey.ControlLocalPlayer"] = new[] { 0xF3360C99BA50EF31UL },
    };
}
