export function documentationUrl(version: string, topic: 'general' | 'camera' = 'general') {
    const url = new URL(topic === 'camera' ? '/help/camera' : '/help', 'https://docs.shutterspool.com');
    if (version) url.searchParams.set('version', `v${version}`);
    return url.href;
}
