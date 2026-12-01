export type Commit = { sha: string; subject: string; message: string; author: string; date: string | null };
export type CommitPage = { head: string; commits: Commit[]; hasMore: boolean };

export function matchingCommits(commits: Commit[], query: string): Commit[] {
  const search = query.trim().toLowerCase();
  return commits.filter(c => [c.sha, c.subject, c.message].some(value => (value || "").toLowerCase().includes(search)));
}

// Pin all pages to the same head, and share requests when typing overlaps a manual load.
export class CommitHistory {
  commits: Commit[] = [];
  head = "";
  hasMore = true;
  private pending: Promise<void> | null = null;
  private fetchPage: (offset: number, head: string) => Promise<CommitPage>;

  constructor(fetchPage: (offset: number, head: string) => Promise<CommitPage>) { this.fetchPage = fetchPage; }

  async loadTo(count: number, changed: () => void = () => {}): Promise<void> {
    while (this.hasMore && this.commits.length < count) {
      if (!this.pending) {
        this.pending = this.fetchPage(this.commits.length, this.head).then(page => {
          this.head = page.head;
          this.commits = [...this.commits, ...page.commits];
          this.hasMore = page.hasMore && page.commits.length > 0;
        }).finally(() => { this.pending = null; });
      }
      await this.pending;
      changed();
    }
  }
}
