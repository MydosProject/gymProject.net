namespace NO23.Web.ViewModels.Member;

public class MemberMessagesViewModel
{
    public IReadOnlyList<MemberConversationListItemViewModel>
        Conversations { get; init; } = [];

    public MemberConversationDetailViewModel?
        ActiveConversation { get; init; }

    // The member's own trainer has no panel account yet, so there is no conversation with them.
    public string? TrainerWithoutPanelName { get; init; }
}