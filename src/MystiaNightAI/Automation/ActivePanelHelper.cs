using System;
using Common.UI.QTEUtility;
using DEYU.AdpUISystem.Managers;
using DEYU.AdpUISystem.PanelCollection;
using NightScene.UI;
using NightScene.UI.CookingUtility;
using NightScene.UI.GuestManagementUtility;
using NightScene.UI.HUDUtility;

namespace MystiaNightAI.Automation;

// 게임의 AdpUIPanelManager 스택에서 현재 열린 패널과 전환 상태를 안전하게 조회하는 유틸리티
public static class ActivePanelHelper
{
    // 현재 패널 스택을 최상단 레이어부터 순회하며 지정한 타입의 열린 패널을 찾는다.
    public static T? findOpenPanel<T>() where T : UIPanelBaseImpl
    {
        try
        {
            if (AdpUIPanelManager.s_Instance == null)
            {
                return null;
            }

            AdpUIPanelManager? panelMgr = AdpUIPanelManager.Instance;
            if (panelMgr == null || panelMgr.m_PanelStack == null)
            {
                return null;
            }

            var layers = panelMgr.m_PanelStack.ToArray();
            for (int i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                if (layer == null)
                {
                    continue;
                }

                var panels = layer.ToArray();
                for (int j = 0; j < panels.Length; j++)
                {
                    UIPanelImpl? panelImpl = panels[j];
                    if (panelImpl == null || !panelImpl.IsPanelOpened || panelImpl.ControlledPanel == null)
                    {
                        continue;
                    }

                    T? casted = panelImpl.ControlledPanel.TryCast<T>();
                    if (casted != null)
                    {
                        return casted;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"패널 조회 오류({typeof(T).Name}): {ex.Message}");
        }

        return null;
    }

    // UI 페이드 애니메이션 등 패널 전환 작업이 아직 진행 중인지 확인한다.
    public static bool isPanelTransitionBusy()
    {
        try
        {
            if (AdpUIPanelManager.s_Instance == null)
            {
                return false;
            }

            return !AdpUIPanelManager.IsPanelFadeOpsClear();
        }
        catch
        {
            return false;
        }
    }

    // 자동 조작 대상 외의 알 수 없는 모달·대화창·일시정지 패널이 열려 있는지 확인한다.
    public static bool hasBlockingUnknownPanelOpen()
    {
        try
        {
            if (AdpUIPanelManager.s_Instance == null)
            {
                return false;
            }

            AdpUIPanelManager? panelMgr = AdpUIPanelManager.Instance;
            if (panelMgr == null || panelMgr.m_PanelStack == null)
            {
                return false;
            }

            var layers = panelMgr.m_PanelStack.ToArray();
            for (int i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                if (layer == null)
                {
                    continue;
                }

                var panels = layer.ToArray();
                for (int j = 0; j < panels.Length; j++)
                {
                    UIPanelImpl? panelImpl = panels[j];
                    if (panelImpl == null || !panelImpl.IsPanelOpened || panelImpl.ControlledPanel == null)
                    {
                        continue;
                    }

                    UIPanelBaseImpl ctrl = panelImpl.ControlledPanel;
                    if (!isKnownAutomationPanel(ctrl))
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"차단 패널 검사 오류: {ex.Message}");
        }

        return false;
    }

    // 자동 영업 시스템이 인식하고 정상 허용하는 패널 타입인지 판별한다.
    private static bool isKnownAutomationPanel(UIPanelBaseImpl panel)
    {
        return panel.TryCast<WorkSceneSustainedPannel>() != null ||
               panel.TryCast<WorkSceneTrayPannel>() != null ||
               panel.TryCast<QTEPannelBase>() != null ||
               panel.TryCast<WorkSceneCookingSelectionPannel>() != null ||
               panel.TryCast<WorkSceneStoragePannel>() != null ||
               panel.TryCast<WorkSceneBinPannel>() != null ||
               panel.TryCast<WorkSceneServePannel>() != null ||
               panel.TryCast<WorkSceneThrowDeliverPanel>() != null;
    }
}
