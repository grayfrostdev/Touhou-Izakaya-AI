using System;
using System.Collections.Generic;
using Common.UI.QTEUtility;
using GameData.Core.MusicUtility;

namespace MystiaNightAI.Automation;

// 신식(QTEPannel) 및 구식(WorkSceneLegacyQTEPannel) 요리 QTE 패널의 노트를 타이밍에 맞춰 자동 연주한다.
public sealed class QteAutoPlayer
{
    private readonly Dictionary<IzakayaMusic.SingleNote.NotePosition, long> heldEndTimes = new();

    // QTE 종료 또는 중단 시 누르고 있던 레인 추적 상태를 초기화한다.
    public void reset()
    {
        heldEndTimes.Clear();
    }

    // 현재 활성화된 QTE 패널의 노트를 검사해 단타 클릭 및 홀드 시작·해제 입력을 수행한다.
    public void tick(QTEPannelBase qtePanel)
    {
        try
        {
            if (qtePanel == null || qtePanel.m_FocusingNotes == null)
            {
                return;
            }

            long nowMs = qtePanel.CurrentTime;
            HashSet<IzakayaMusic.SingleNote.NotePosition> activeHoldLanes = new();

            foreach (var pair in qtePanel.m_FocusingNotes)
            {
                IzakayaMusic.SingleNote.NotePosition laneKey = pair.Key;
                var notes = pair.Value;
                if (notes == null || notes.Count == 0)
                {
                    continue;
                }

                IzakayaMusic.SingleNote.NotePosition pressPos =
                    laneKey == IzakayaMusic.SingleNote.NotePosition.Any
                        ? IzakayaMusic.SingleNote.NotePosition.Left
                        : laneKey;

                for (int i = 0; i < notes.Count; i++)
                {
                    NoteHeadBase? note = notes[i];
                    if (note == null || note.m_HasRemoved)
                    {
                        continue;
                    }

                    IzakayaMusic.SingleNote info = note.NoteInfo;
                    IzakayaMusic.SingleNote.NoteType noteType = info.Type;

                    if (noteType == IzakayaMusic.SingleNote.NoteType.Single ||
                        noteType == IzakayaMusic.SingleNote.NoteType.Hold ||
                        noteType == IzakayaMusic.SingleNote.NoteType.HoldSingle)
                    {
                        bool isHoldStart = noteType == IzakayaMusic.SingleNote.NoteType.Hold ||
                                           noteType == IzakayaMusic.SingleNote.NoteType.HoldSingle;
                        if (isHoldStart && note.m_HasPressed && nowMs < info.EndTime)
                        {
                            activeHoldLanes.Add(pressPos);
                        }

                        // 오프셋 없이 노트가 정의된 원본 정박 시각에 도달했을 때 입력한다.
                        if (!note.m_HasPressed && nowMs >= info.StartTime)
                        {
                            qtePanel.TryClickCurrentNote(pressPos);
                            if (isHoldStart)
                            {
                                heldEndTimes[pressPos] = info.EndTime;
                                activeHoldLanes.Add(pressPos);
                            }
                        }
                    }
                    else if (noteType == IzakayaMusic.SingleNote.NoteType.HoldEnd)
                    {
                        activeHoldLanes.Add(pressPos);
                        // 홀드 종료도 오프셋 없이 원본 정박 시각에 맞춰 키를 뗀다.
                        if (nowMs >= info.StartTime)
                        {
                            qtePanel.TryReleaseCurrentNote(pressPos);
                            heldEndTimes.Remove(pressPos);
                        }
                    }
                }
            }

            // 홀드 종료 시각이 지나거나 더 이상 진행 중인 홀드 노트가 없는 레인만 안전하게 키를 뗀다.
            if (heldEndTimes.Count > 0)
            {
                List<IzakayaMusic.SingleNote.NotePosition> toRelease = new();
                foreach (var entry in heldEndTimes)
                {
                    if (activeHoldLanes.Contains(entry.Key) || nowMs < entry.Value)
                    {
                        continue;
                    }

                    toRelease.Add(entry.Key);
                }

                foreach (IzakayaMusic.SingleNote.NotePosition relPos in toRelease)
                {
                    qtePanel.TryReleaseCurrentNote(relPos);
                    heldEndTimes.Remove(relPos);
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"QTE 자동 입력 처리 오류: {ex.Message}");
        }
    }
}
