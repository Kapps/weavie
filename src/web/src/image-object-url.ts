// Cached images, thumbnails and lightboxes can each outlive the others. The last owner revokes the URL.
const owners = new Map<string, number>();

export function createImageUrl(blob: Blob): string {
  const url = URL.createObjectURL(blob);
  owners.set(url, 1);
  return url;
}

export function retainImageUrl(url: string): string {
  const count = owners.get(url);
  if (count !== undefined) owners.set(url, count + 1);
  return url;
}

export function releaseImageUrl(url: string): void {
  const count = owners.get(url);
  if (count === undefined) return;
  if (count > 1) {
    owners.set(url, count - 1);
  } else {
    owners.delete(url);
    URL.revokeObjectURL(url);
  }
}
