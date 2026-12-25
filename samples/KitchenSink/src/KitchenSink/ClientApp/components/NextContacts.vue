<script setup lang="ts">
import type { InfiniteScrollActionSlotProps } from '@inertiajs/core';
import { Button } from '@/components/ui/button';

defineProps<InfiniteScrollActionSlotProps>();
</script>

<template>
    <div v-if="loading || failed || manualMode" class="py-3 text-center text-sm text-muted-foreground">
        <p v-if="loading" role="status">Loading more contacts...</p>
        <template v-else-if="failed">
            <p role="alert" class="mb-2">Couldn’t load more contacts.</p>
            <Button variant="outline" @click="fetch()">Retry</Button>
        </template>
        <Button v-else-if="hasMore" variant="outline" @click="fetch()">Load More</Button>
        <p v-else>No more contacts.</p>
    </div>
</template>
