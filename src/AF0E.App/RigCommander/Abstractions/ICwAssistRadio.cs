namespace RigCommander.Abstractions;

public interface ICwAssistRadio
{
    bool GetAudioPeakFilter();
    void SetAudioPeakFilter(bool enabled);
    void AutoZeroBeat();
}
